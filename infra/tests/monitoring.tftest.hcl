# Offline tests for monitoring.tf. The google provider is mocked, so no
# credentials, network access or state are involved. Run with `tofu test`
# after `tofu init -backend=false`.
#
# Every run uses command = plan. The Discord notification channel's `name` is a
# computed attribute that is normally only known after apply, so it is pinned
# with override_resource below. That lets the notification_channels assertions
# run at plan time and avoids mock-applying the whole root module (including the
# large google_cloud_run_v2_service schema).
#
# Values here are obviously fake: the webhook URL is not a real webhook, and
# nothing asserts on, or prints, a real secret. Assertions that read the
# sensitive webhook URL (or push_config, which contains it) are wrapped in
# nonsensitive(), and no error_message contains the URL.
#
# If CI reports a mock-generation or override error on the runs that create the
# Discord relay ("discord_only_creates_relay_and_policy" and
# "both_attach_both_channels"), the fallbacks are: (a) drop the
# override_resource block and switch those runs to command = apply, or (b)
# additionally add override_resource blocks (with no values) for
# google_cloud_run_v2_service.api and the other root-module resources so none
# of them need generated mock data.

mock_provider "google" {}

# Applies to every instance of the (count-based) resource; harmless when
# count = 0. Only the computed `name` attribute is overridden.
override_resource {
  target = google_monitoring_notification_channel.discord
  values = {
    name = "projects/test-project/notificationChannels/456"
  }
}

variables {
  project_id     = "test-project"
  project_number = "123456789012"
  region         = "us-central1"
  manage_apis    = false
}

run "default_creates_nothing" {
  command = plan

  assert {
    condition     = length(google_pubsub_topic.alerts) == 0
    error_message = "The Pub/Sub topic must not exist when no destination is configured."
  }

  assert {
    condition     = length(google_pubsub_subscription.discord) == 0
    error_message = "The Pub/Sub subscription must not exist when no destination is configured."
  }

  assert {
    condition     = length(google_pubsub_topic_iam_member.monitoring_publisher) == 0
    error_message = "The topic publisher grant must not exist when no destination is configured."
  }

  assert {
    condition     = length(google_monitoring_notification_channel.discord) == 0
    error_message = "The Discord notification channel must not exist when no destination is configured."
  }

  assert {
    condition     = length(google_monitoring_alert_policy.api_5xx) == 0
    error_message = "No alert policy should exist when no destination is configured."
  }
}

run "sms_only_creates_policy_only" {
  command = plan

  variables {
    alert_sms_channel_name = "projects/test-project/notificationChannels/123"
  }

  assert {
    condition     = length(google_pubsub_topic.alerts) == 0
    error_message = "The Pub/Sub topic must not exist when only SMS is configured."
  }

  assert {
    condition     = length(google_pubsub_subscription.discord) == 0
    error_message = "The Pub/Sub subscription must not exist when only SMS is configured."
  }

  assert {
    condition     = length(google_pubsub_topic_iam_member.monitoring_publisher) == 0
    error_message = "The topic publisher grant must not exist when only SMS is configured."
  }

  assert {
    condition     = length(google_monitoring_notification_channel.discord) == 0
    error_message = "The Discord notification channel must not exist when only SMS is configured."
  }

  assert {
    condition     = length(google_monitoring_alert_policy.api_5xx) == 1
    error_message = "Expected exactly one alert policy."
  }

  assert {
    condition     = length(google_monitoring_alert_policy.api_5xx[0].notification_channels) == 1
    error_message = "With SMS only the policy must notify exactly one channel."
  }

  assert {
    condition     = google_monitoring_alert_policy.api_5xx[0].notification_channels[0] == var.alert_sms_channel_name
    error_message = "The SMS channel name must be attached to the policy."
  }

  assert {
    condition     = google_monitoring_alert_policy.api_5xx[0].conditions[0].condition_threshold[0].threshold_value == var.alert_5xx_threshold - 1
    error_message = "threshold_value must be alert_5xx_threshold - 1 (COMPARISON_GT)."
  }

  assert {
    condition     = google_monitoring_alert_policy.api_5xx[0].conditions[0].condition_threshold[0].threshold_value == 1
    error_message = "Default threshold of 2 should give threshold_value 1."
  }

  assert {
    condition     = google_monitoring_alert_policy.api_5xx[0].conditions[0].condition_threshold[0].aggregations[0].alignment_period == "3600s"
    error_message = "Default window should give alignment_period 3600s."
  }

  assert {
    condition     = google_monitoring_alert_policy.api_5xx[0].severity == "ERROR"
    error_message = "Severity must be ERROR."
  }

  assert {
    condition     = google_monitoring_alert_policy.api_5xx[0].conditions[0].condition_threshold[0].duration == "0s"
    error_message = "duration must be 0s."
  }

  assert {
    condition     = google_monitoring_alert_policy.api_5xx[0].alert_strategy[0].auto_close == "1800s"
    error_message = "auto_close must be 1800s."
  }

  assert {
    condition     = length(google_monitoring_alert_policy.api_5xx[0].alert_strategy[0].notification_prompts) == 1 && google_monitoring_alert_policy.api_5xx[0].alert_strategy[0].notification_prompts[0] == "OPENED"
    error_message = "notification_prompts must be exactly [\"OPENED\"]."
  }

  assert {
    condition     = strcontains(google_monitoring_alert_policy.api_5xx[0].conditions[0].condition_threshold[0].filter, "response_code_class = \"5xx\"")
    error_message = "Filter must select the 5xx response code class."
  }

  assert {
    condition     = strcontains(google_monitoring_alert_policy.api_5xx[0].conditions[0].condition_threshold[0].filter, "resource.labels.service_name = \"osrs-api\"")
    error_message = "Filter must select the osrs-api service."
  }

  assert {
    condition     = strcontains(google_monitoring_alert_policy.api_5xx[0].documentation[0].content, "within 60 minutes")
    error_message = "Documentation must state the default 60 minute window."
  }

  assert {
    condition     = strcontains(google_monitoring_alert_policy.api_5xx[0].documentation[0].subject, "osrs-api")
    error_message = "Documentation subject must name the osrs-api service."
  }
}

run "discord_only_creates_relay_and_policy" {
  command = plan

  variables {
    alert_discord_webhook_url = "https://discord.com/api/webhooks/123/fake-token-for-tests"
  }

  assert {
    condition     = length(google_pubsub_topic.alerts) == 1
    error_message = "Expected exactly one Pub/Sub topic."
  }

  assert {
    condition     = length(google_pubsub_subscription.discord) == 1
    error_message = "Expected exactly one Pub/Sub subscription."
  }

  assert {
    condition     = length(google_pubsub_topic_iam_member.monitoring_publisher) == 1
    error_message = "Expected exactly one topic publisher grant."
  }

  assert {
    condition     = length(google_monitoring_notification_channel.discord) == 1
    error_message = "Expected exactly one Discord notification channel."
  }

  assert {
    condition     = length(google_monitoring_alert_policy.api_5xx) == 1
    error_message = "Expected exactly one alert policy."
  }

  assert {
    condition     = google_monitoring_notification_channel.discord[0].type == "pubsub"
    error_message = "Channel type must be pubsub."
  }

  assert {
    condition     = google_monitoring_notification_channel.discord[0].labels["topic"] == "projects/test-project/topics/osrs-api-alerts"
    error_message = "Channel must publish to the alerts topic."
  }

  assert {
    condition     = google_pubsub_topic.alerts[0].name == "osrs-api-alerts"
    error_message = "The topic must be named osrs-api-alerts."
  }

  assert {
    condition     = google_monitoring_notification_channel.discord[0].force_delete == true
    error_message = "The channel must use force_delete so it can be destroyed while the policy references it."
  }

  assert {
    condition     = google_pubsub_subscription.discord[0].name == "osrs-api-alerts-discord"
    error_message = "The subscription must be named osrs-api-alerts-discord."
  }

  assert {
    condition     = google_pubsub_subscription.discord[0].retry_policy[0].minimum_backoff == "10s"
    error_message = "Minimum retry backoff must be 10s."
  }

  assert {
    condition     = google_pubsub_subscription.discord[0].retry_policy[0].maximum_backoff == "600s"
    error_message = "Maximum retry backoff must be 600s."
  }

  assert {
    condition     = google_pubsub_topic_iam_member.monitoring_publisher[0].topic == "osrs-api-alerts"
    error_message = "The publisher grant must be on the osrs-api-alerts topic."
  }

  assert {
    condition     = google_pubsub_topic_iam_member.monitoring_publisher[0].role == "roles/pubsub.publisher"
    error_message = "Monitoring must be granted the publisher role."
  }

  assert {
    condition     = google_pubsub_topic_iam_member.monitoring_publisher[0].member == "serviceAccount:service-123456789012@gcp-sa-monitoring-notification.iam.gserviceaccount.com"
    error_message = "The publisher must be the Monitoring notification service agent of the project number."
  }

  assert {
    condition     = nonsensitive(google_pubsub_subscription.discord[0].push_config[0].push_endpoint) == "https://discord.com/api/webhooks/123/fake-token-for-tests"
    error_message = "The subscription must push to the configured webhook."
  }

  assert {
    condition     = google_pubsub_subscription.discord[0].push_config[0].no_wrapper[0].write_metadata == true
    error_message = "write_metadata must be on so the Content-Type attribute becomes a header."
  }

  assert {
    condition     = google_pubsub_subscription.discord[0].expiration_policy[0].ttl == ""
    error_message = "The subscription must never expire."
  }

  assert {
    condition     = google_pubsub_subscription.discord[0].message_retention_duration == "3600s"
    error_message = "Retention must be one hour."
  }

  assert {
    condition     = google_pubsub_subscription.discord[0].message_transforms[0].javascript_udf[0].function_name == "discordRelay"
    error_message = "The UDF function name must be discordRelay."
  }

  assert {
    condition     = strcontains(google_pubsub_subscription.discord[0].message_transforms[0].javascript_udf[0].code, "function discordRelay(")
    error_message = "The UDF code must define discordRelay."
  }

  assert {
    condition     = strcontains(google_pubsub_subscription.discord[0].message_transforms[0].javascript_udf[0].code, "Content-Type")
    error_message = "The UDF code must set the Content-Type attribute."
  }

  assert {
    condition     = length(google_pubsub_subscription.discord[0].message_transforms[0].javascript_udf[0].code) < 20000
    error_message = "The UDF code must stay under the 20 KB limit."
  }

  assert {
    condition     = length(google_monitoring_alert_policy.api_5xx[0].notification_channels) == 1
    error_message = "With Discord only the policy must notify exactly one channel."
  }

  assert {
    condition     = google_monitoring_alert_policy.api_5xx[0].notification_channels[0] == "projects/test-project/notificationChannels/456"
    error_message = "The Discord channel name must be attached to the policy."
  }
}

run "both_attach_both_channels" {
  command = plan

  variables {
    alert_discord_webhook_url = "https://discord.com/api/webhooks/123/fake-token-for-tests"
    alert_sms_channel_name    = "projects/test-project/notificationChannels/123"
  }

  assert {
    condition     = length(google_monitoring_alert_policy.api_5xx) == 1
    error_message = "Expected exactly one alert policy."
  }

  assert {
    condition     = length(google_pubsub_subscription.discord) == 1
    error_message = "Expected exactly one Pub/Sub subscription."
  }

  assert {
    condition     = length(google_monitoring_alert_policy.api_5xx[0].notification_channels) == 2
    error_message = "With both destinations the policy must notify two channels."
  }

  assert {
    condition     = contains(tolist(google_monitoring_alert_policy.api_5xx[0].notification_channels), "projects/test-project/notificationChannels/456")
    error_message = "The Discord channel name must be attached to the policy."
  }

  assert {
    condition     = contains(tolist(google_monitoring_alert_policy.api_5xx[0].notification_channels), var.alert_sms_channel_name)
    error_message = "The SMS channel name must be attached to the policy."
  }
}

run "overridden_threshold_and_window" {
  command = plan

  variables {
    alert_sms_channel_name   = "projects/test-project/notificationChannels/123"
    alert_5xx_threshold      = 5
    alert_5xx_window_seconds = 600
  }

  assert {
    condition     = google_monitoring_alert_policy.api_5xx[0].conditions[0].condition_threshold[0].threshold_value == 4
    error_message = "Threshold 5 should give threshold_value 4."
  }

  assert {
    condition     = google_monitoring_alert_policy.api_5xx[0].conditions[0].condition_threshold[0].aggregations[0].alignment_period == "600s"
    error_message = "Window 600 should give alignment_period 600s."
  }
}

run "discord_url_with_surrounding_whitespace_is_trimmed" {
  command = plan

  variables {
    alert_discord_webhook_url = "  https://discord.com/api/webhooks/123/fake-token-for-tests\n"
  }

  assert {
    condition     = length(google_pubsub_subscription.discord) == 1
    error_message = "Expected exactly one Pub/Sub subscription."
  }

  assert {
    condition     = nonsensitive(google_pubsub_subscription.discord[0].push_config[0].push_endpoint) == "https://discord.com/api/webhooks/123/fake-token-for-tests"
    error_message = "The webhook URL must be trimmed before it is used as the push endpoint."
  }
}

run "whitespace_only_discord_url_without_sms_creates_nothing" {
  command = plan

  variables {
    alert_discord_webhook_url = "  \n  "
  }

  assert {
    condition     = length(google_pubsub_topic.alerts) == 0
    error_message = "The Pub/Sub topic must not exist for a whitespace-only webhook URL."
  }

  assert {
    condition     = length(google_pubsub_subscription.discord) == 0
    error_message = "The Pub/Sub subscription must not exist for a whitespace-only webhook URL."
  }

  assert {
    condition     = length(google_pubsub_topic_iam_member.monitoring_publisher) == 0
    error_message = "The topic publisher grant must not exist for a whitespace-only webhook URL."
  }

  assert {
    condition     = length(google_monitoring_notification_channel.discord) == 0
    error_message = "The Discord notification channel must not exist for a whitespace-only webhook URL."
  }

  assert {
    condition     = length(google_monitoring_alert_policy.api_5xx) == 0
    error_message = "A whitespace-only webhook URL must not create a policy."
  }
}

run "whitespace_only_discord_url_with_sms_is_sms_only" {
  command = plan

  variables {
    alert_discord_webhook_url = "  \n  "
    alert_sms_channel_name    = "projects/test-project/notificationChannels/123"
  }

  assert {
    condition     = length(google_pubsub_topic.alerts) == 0
    error_message = "The Pub/Sub topic must not exist for a whitespace-only webhook URL."
  }

  assert {
    condition     = length(google_pubsub_subscription.discord) == 0
    error_message = "The Pub/Sub subscription must not exist for a whitespace-only webhook URL."
  }

  assert {
    condition     = length(google_pubsub_topic_iam_member.monitoring_publisher) == 0
    error_message = "The topic publisher grant must not exist for a whitespace-only webhook URL."
  }

  assert {
    condition     = length(google_monitoring_notification_channel.discord) == 0
    error_message = "The Discord notification channel must not exist for a whitespace-only webhook URL."
  }

  assert {
    condition     = length(google_monitoring_alert_policy.api_5xx[0].notification_channels) == 1
    error_message = "A whitespace-only webhook URL must not add a notification channel."
  }
}

run "sms_name_with_trailing_newline_is_trimmed" {
  command = plan

  variables {
    alert_sms_channel_name = "projects/test-project/notificationChannels/123\n"
  }

  assert {
    condition     = length(google_monitoring_alert_policy.api_5xx[0].notification_channels) == 1
    error_message = "The SMS channel must be attached once."
  }

  assert {
    condition     = google_monitoring_alert_policy.api_5xx[0].notification_channels[0] == "projects/test-project/notificationChannels/123"
    error_message = "The SMS channel name must be trimmed before it is attached to the policy."
  }
}

run "whitespace_only_sms_name_without_discord_creates_nothing" {
  command = plan

  variables {
    alert_sms_channel_name = "  \n "
  }

  assert {
    condition     = length(google_monitoring_alert_policy.api_5xx) == 0
    error_message = "A whitespace-only SMS name must not create a policy."
  }
}

run "whitespace_only_sms_name_is_ignored_with_discord" {
  command = plan

  variables {
    alert_discord_webhook_url = "https://discord.com/api/webhooks/123/fake-token-for-tests"
    alert_sms_channel_name    = "  \n "
  }

  assert {
    condition     = length(google_monitoring_alert_policy.api_5xx[0].notification_channels) == 1
    error_message = "A whitespace-only SMS name must not add a notification channel."
  }
}

run "threshold_one_accepted" {
  command = plan

  variables {
    alert_sms_channel_name = "projects/test-project/notificationChannels/123"
    alert_5xx_threshold    = 1
  }

  assert {
    condition     = google_monitoring_alert_policy.api_5xx[0].conditions[0].condition_threshold[0].threshold_value == 0
    error_message = "Threshold 1 should give threshold_value 0."
  }
}

run "window_60_accepted" {
  command = plan

  variables {
    alert_sms_channel_name   = "projects/test-project/notificationChannels/123"
    alert_5xx_window_seconds = 60
  }

  assert {
    condition     = google_monitoring_alert_policy.api_5xx[0].conditions[0].condition_threshold[0].aggregations[0].alignment_period == "60s"
    error_message = "Window 60 should give alignment_period 60s."
  }
}

run "window_90000_accepted" {
  command = plan

  variables {
    alert_sms_channel_name   = "projects/test-project/notificationChannels/123"
    alert_5xx_window_seconds = 90000
  }

  assert {
    condition     = google_monitoring_alert_policy.api_5xx[0].conditions[0].condition_threshold[0].aggregations[0].alignment_period == "90000s"
    error_message = "Window 90000 should give alignment_period 90000s."
  }
}

run "threshold_zero_rejected" {
  command = plan

  variables {
    alert_5xx_threshold = 0
  }

  expect_failures = [var.alert_5xx_threshold]
}

run "threshold_fractional_rejected" {
  command = plan

  variables {
    alert_5xx_threshold = 1.5
  }

  expect_failures = [var.alert_5xx_threshold]
}

run "window_not_multiple_of_60_rejected" {
  command = plan

  variables {
    alert_5xx_window_seconds = 90
  }

  expect_failures = [var.alert_5xx_window_seconds]
}

run "window_zero_rejected" {
  command = plan

  variables {
    alert_5xx_window_seconds = 0
  }

  expect_failures = [var.alert_5xx_window_seconds]
}

run "window_too_large_rejected" {
  command = plan

  variables {
    alert_5xx_window_seconds = 90060
  }

  expect_failures = [var.alert_5xx_window_seconds]
}

run "malformed_sms_channel_name_rejected" {
  command = plan

  variables {
    alert_sms_channel_name = "not-a-channel-name"
  }

  expect_failures = [var.alert_sms_channel_name]
}

run "sms_channel_name_with_internal_space_rejected" {
  command = plan

  variables {
    alert_sms_channel_name = "projects/test project/notificationChannels/123"
  }

  expect_failures = [var.alert_sms_channel_name]
}

run "discordapp_host_accepted" {
  command = plan

  variables {
    alert_discord_webhook_url = "https://discordapp.com/api/webhooks/123/fake-token"
  }

  assert {
    condition     = length(google_pubsub_subscription.discord) == 1
    error_message = "Expected exactly one Pub/Sub subscription."
  }
}

run "versioned_path_and_underscore_dash_token_accepted" {
  command = plan

  variables {
    alert_discord_webhook_url = "https://discord.com/api/v10/webhooks/123/fake_token-2"
  }

  assert {
    condition     = length(google_pubsub_subscription.discord) == 1
    error_message = "Expected exactly one Pub/Sub subscription."
  }
}

run "discord_url_not_a_url_rejected" {
  command = plan

  variables {
    alert_discord_webhook_url = "not-a-url"
  }

  expect_failures = [var.alert_discord_webhook_url]
}

run "discord_url_http_scheme_rejected" {
  command = plan

  variables {
    alert_discord_webhook_url = "http://discord.com/api/webhooks/123/x"
  }

  expect_failures = [var.alert_discord_webhook_url]
}

run "discord_url_lookalike_host_rejected" {
  command = plan

  variables {
    alert_discord_webhook_url = "https://discord.com.evil.example/api/webhooks/123/x"
  }

  expect_failures = [var.alert_discord_webhook_url]
}

run "discord_url_other_host_rejected" {
  command = plan

  variables {
    alert_discord_webhook_url = "https://example.com/api/webhooks/123/x"
  }

  expect_failures = [var.alert_discord_webhook_url]
}

run "discord_url_query_string_rejected" {
  command = plan

  variables {
    alert_discord_webhook_url = "https://discord.com/api/webhooks/123/x?wait=true"
  }

  expect_failures = [var.alert_discord_webhook_url]
}

run "discord_url_empty_token_rejected" {
  command = plan

  variables {
    alert_discord_webhook_url = "https://discord.com/api/webhooks/123/"
  }

  expect_failures = [var.alert_discord_webhook_url]
}

run "discord_url_non_numeric_id_rejected" {
  command = plan

  variables {
    alert_discord_webhook_url = "https://discord.com/api/webhooks/abc/x"
  }

  expect_failures = [var.alert_discord_webhook_url]
}

run "project_number_letters_rejected" {
  command = plan

  variables {
    project_number = "abc"
  }

  expect_failures = [var.project_number]
}

run "project_number_empty_rejected" {
  command = plan

  variables {
    project_number = ""
  }

  expect_failures = [var.project_number]
}
