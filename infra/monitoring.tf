# 5xx alerting for the osrs-api Cloud Run service.
#
# What it does: opens an incident when osrs-api returns alert_5xx_threshold or
# more 5xx responses within alert_5xx_window_seconds (defaults: 2 within 60
# minutes). 4xx responses never alert. Alerts go to text message (SMS), to
# Discord, or to both:
#   - SMS: an SMS notification channel the owner creates and verifies in the
#     Cloud console, referenced by resource name in alert_sms_channel_name (the
#     ALERT_SMS_CHANNEL_NAME variable). The phone number never enters the repo,
#     GitHub or the OpenTofu state.
#   - Discord: a relay built here. A Cloud Monitoring Pub/Sub notification
#     channel publishes each incident to a topic; a push subscription rewrites
#     it with a JavaScript UDF (discord_relay_udf.js) into Discord's JSON and
#     pushes it to the webhook in alert_discord_webhook_url (the
#     DISCORD_WEBHOOK_URL secret).
# Either destination works alone. Everything is off (zero resources, no plan
# diff) until at least one of them is set.
#
# PREREQUISITES - do these BEFORE setting the secret or variable:
#   1. The deploy (Workload Identity Federation) service account needs
#      roles/monitoring.editor on the project (SMS and Discord), and, for
#      Discord only, roles/pubsub.admin (roles/pubsub.editor is not enough: it
#      lacks pubsub.topics.setIamPolicy, which the publisher grant needs). The
#      same roles are needed to destroy these resources later.
#   2. monitoring.googleapis.com is enabled by default in new projects. The
#      Pub/Sub API (pubsub.googleapis.com) is NOT on Google's enabled-by-default
#      list and must be enabled for the Discord relay; it was enabled in the
#      oldschoolrunescapetool project at the time of writing. Check with:
#        gcloud services list --enabled --project=oldschoolrunescapetool --filter="config.name=pubsub.googleapis.com"
#      and enable with:
#        gcloud services enable pubsub.googleapis.com --project=oldschoolrunescapetool
#      Neither API is in local.required_apis in main.tf, so manage_apis does
#      not manage them.
#
# What breaks the deploy (plan/apply fails, so application deploys are blocked
# until it is corrected or unset): a malformed webhook URL or SMS channel name;
# an SMS channel that has since been deleted; the roles above missing or
# removed (403); the Pub/Sub API not enabled (SERVICE_DISABLED / 403 at apply);
# a secret or variable set before the roles were granted.
#
# What fails silently (the deploy stays green but alerts are lost): a Discord
# webhook that was deleted or regenerated without updating the secret (Pub/Sub
# retries for an hour, then drops the message); Monitoring not allowed to
# publish to the topic (visible only in the notification_channel_events log); a
# relay that Discord rejects. Because of the last two, run the end-to-end test
# in README.md after the first deploy. It is mandatory: one link, a UDF-set
# Content-Type attribute becoming the HTTP header (needed by Discord), follows
# from Google's documented processing order (UDF, then payload unwrapping with
# write_metadata) but is not documented end to end.
#
# Privacy: the webhook URL is stored in plain text in the OpenTofu state (GCS
# bucket) and in the saved plan on the runner, and is readable on the
# subscription by anyone with pubsub.subscriptions.get (project Viewer). The
# variable is sensitive, so it is redacted in plan output, and no output
# exposes it. Never put it in a committed tfvars file. A leaked webhook can only
# post to one channel; delete it in Discord, create a new one and update the
# secret.
#
# Incident lifecycle: see the comment on the alert policy below.

locals {
  # Trimmed so a stray newline in the GitHub variable/secret cannot break the value.
  sms_channel_name    = trimspace(var.alert_sms_channel_name)
  discord_webhook_url = trimspace(var.alert_discord_webhook_url) # sensitive

  sms_enabled = local.sms_channel_name != ""
  # nonsensitive is safe: this reveals only whether a URL was supplied, never the URL.
  discord_enabled = nonsensitive(local.discord_webhook_url != "")

  # Either destination alone enables alerting; with neither, nothing below exists.
  alerting_enabled = local.sms_enabled || local.discord_enabled
  discord_count    = local.discord_enabled ? 1 : 0

  # Created by Google when the first Pub/Sub notification channel is added to the project.
  monitoring_notification_agent = "serviceAccount:service-${var.project_number}@gcp-sa-monitoring-notification.iam.gserviceaccount.com"
}

# --- Discord relay: Monitoring -> Pub/Sub topic -> push subscription (UDF) -> Discord ---

resource "google_pubsub_topic" "alerts" {
  count   = local.discord_count
  project = var.project_id
  name    = "osrs-api-alerts"
}

resource "google_monitoring_notification_channel" "discord" {
  count        = local.discord_count
  project      = var.project_id
  display_name = "OSRS API alerts (Discord via Pub/Sub)"
  description  = "Publishes incidents to Pub/Sub; a push subscription reformats them for a Discord webhook."
  type         = "pubsub"
  labels = {
    # Built from the topic name (known at plan time), not .id, while keeping the dependency on the topic.
    topic = "projects/${var.project_id}/topics/${google_pubsub_topic.alerts[0].name}"
  }
  # Lets Discord be switched off while SMS stays on without an ordering failure.
  force_delete = true
}

resource "google_pubsub_topic_iam_member" "monitoring_publisher" {
  count   = local.discord_count
  project = var.project_id
  topic   = google_pubsub_topic.alerts[0].name
  role    = "roles/pubsub.publisher"
  member  = local.monitoring_notification_agent

  # The service agent may not exist until the first Pub/Sub channel has been created.
  depends_on = [google_monitoring_notification_channel.discord]
}

resource "google_pubsub_subscription" "discord" {
  count   = local.discord_count
  project = var.project_id
  name    = "osrs-api-alerts-discord"
  topic   = google_pubsub_topic.alerts[0].id

  # A failed delivery is retried with backoff for up to an hour, then dropped.
  message_retention_duration = "3600s"

  # Never expire: the default deletes a subscription after 31 days without a successful push.
  expiration_policy {
    ttl = ""
  }

  retry_policy {
    minimum_backoff = "10s"
    maximum_backoff = "600s"
  }

  # Rewrites the Monitoring incident JSON into Discord's {"content": ...} and sets a
  # Content-Type attribute, which write_metadata turns into the HTTP header Discord requires.
  message_transforms {
    javascript_udf {
      function_name = "discordRelay"
      code          = file("${path.module}/discord_relay_udf.js")
    }
  }

  push_config {
    push_endpoint = local.discord_webhook_url

    no_wrapper {
      write_metadata = true
    }
  }
}

resource "google_monitoring_alert_policy" "api_5xx" {
  count        = local.alerting_enabled ? 1 : 0
  project      = var.project_id
  display_name = "osrs-api: 5xx responses"
  combiner     = "OR"
  severity     = "ERROR"

  conditions {
    display_name = "osrs-api 5xx count over rolling window"
    condition_threshold {
      filter = join(" AND ", [
        "resource.type = \"cloud_run_revision\"",
        "resource.labels.service_name = \"${google_cloud_run_v2_service.api.name}\"",
        "metric.type = \"run.googleapis.com/request_count\"",
        "metric.labels.response_code_class = \"5xx\"",
      ])
      comparison      = "COMPARISON_GT"
      threshold_value = var.alert_5xx_threshold - 1
      duration        = "0s"
      aggregations {
        alignment_period     = "${var.alert_5xx_window_seconds}s"
        per_series_aligner   = "ALIGN_SUM"
        cross_series_reducer = "REDUCE_SUM"
        # "label" (singular) here vs "labels" in the filter is intentional: each follows the documented convention for its field.
        group_by_fields = ["resource.label.service_name"]
      }
      trigger {
        count = 1
      }
    }
  }

  # Incident lifecycle: an incident opens once per burst of errors. The rolling
  # sum stays above the threshold for up to one window after the last 5xx, and
  # auto-close then needs 30 more minutes without data, so the incident stays
  # open for roughly window + 30 minutes after the last 5xx (about 90 minutes
  # with the defaults). Further errors during that time do not send another
  # notification.
  alert_strategy {
    auto_close           = "1800s"
    notification_prompts = ["OPENED"]
  }

  notification_channels = concat(
    google_monitoring_notification_channel.discord[*].name,
    local.sms_enabled ? [local.sms_channel_name] : [],
  )

  # Do not go live before the relay can receive and deliver.
  depends_on = [
    google_pubsub_topic_iam_member.monitoring_publisher,
    google_pubsub_subscription.discord,
  ]

  documentation {
    mime_type = "text/markdown"
    subject   = "${google_cloud_run_v2_service.api.name} is returning 5xx errors"
    content   = <<-EOT
      ${google_cloud_run_v2_service.api.name} returned ${var.alert_5xx_threshold}+ 5xx responses within ${var.alert_5xx_window_seconds / 60} minutes.

      Logs Explorer query: `resource.type="cloud_run_revision" resource.labels.service_name="${google_cloud_run_v2_service.api.name}" httpRequest.status>=500`

      A 502 on /api/prices/* means the upstream wiki price feed failed or changed shape.

      This incident stays open for roughly the window plus 30 minutes after the last 5xx, and further errors during that time do not send another notification.
    EOT
  }

  user_labels = {
    service = google_cloud_run_v2_service.api.name
  }
}
