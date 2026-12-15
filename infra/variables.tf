variable "project_id" {
  description = "GCP project ID — must be supplied explicitly; no default to prevent accidental local applies against production"
  type        = string
}

variable "region" {
  description = "GCP region for Cloud Run — must be supplied explicitly; no default to prevent configuration drift"
  type        = string
}

variable "registry_region" {
  description = "Region of the Artifact Registry repository (used to build the image hostname). Defaults to var.region but can be set independently if the registry lives in a different region."
  type        = string
  default     = ""
}

variable "image_tag" {
  description = "Docker image tag to deploy (typically the git commit SHA)"
  type        = string
  default     = "latest"
}

variable "manage_apis" {
  description = <<-EOT
    When true, Tofu will enable the required GCP APIs via google_project_service.
    Requires the WIF service account to have roles/serviceusage.serviceUsageAdmin
    (or a custom role with serviceusage.services.enable + serviceusage.services.list).

    The canonical list of services is defined in local.required_apis in main.tf.

    Set to false if the APIs are already enabled or if you prefer to manage them
    out-of-band. To enable them manually, run:
      gcloud services enable $(tofu output -raw required_apis_csv) --project=<project_id>
    or inspect local.required_apis in main.tf and enable each service listed there.
  EOT
  type        = bool
  default     = true
}

variable "invoker_principals" {
  description = <<-EOT
    List of IAM member strings (e.g. "serviceAccount:foo@project.iam.gserviceaccount.com")
    that should be granted roles/run.invoker on this service.

    NOTE: the osrs-ui Cloud Run service account is granted invoker by the UI
    infra module (osrs-calc-ui/infra/main.tf) using a data source, so it does
    not need to be listed here. Use this variable for any additional principals
    (e.g. developers or other services) that need direct invoke access.
  EOT
  type        = list(string)
  default     = []
}

variable "project_number" {
  description = "Numeric GCP project number (not the project ID). Names the Cloud Monitoring notification service agent that publishes alerts to Pub/Sub. Not a secret."
  type        = string

  validation {
    condition     = can(regex("^[0-9]+$", var.project_number))
    error_message = "project_number must be the numeric project number (digits only)."
  }
}

variable "alert_discord_webhook_url" {
  description = "Discord webhook URL that receives alerts through the Pub/Sub relay. Supply via TF_VAR_alert_discord_webhook_url from the DISCORD_WEBHOOK_URL GitHub environment secret; never commit. Empty means no Discord alerts."
  type        = string
  default     = ""
  sensitive   = true

  validation {
    condition     = trimspace(var.alert_discord_webhook_url) == "" || can(regex("^https://((canary|ptb)\\.)?discord(app)?\\.com/api/(v[0-9]+/)?webhooks/[0-9]+/[A-Za-z0-9_-]+$", trimspace(var.alert_discord_webhook_url)))
    error_message = "alert_discord_webhook_url must be empty or a Discord webhook URL of the form https://discord.com/api/webhooks/<id>/<token> (the discordapp.com, canary. and ptb. hosts and an /api/v<N>/ path are also accepted), with no query string or trailing slash. The value is not shown because it is sensitive."
  }
}

variable "alert_sms_channel_name" {
  description = "Resource name (projects/<id>/notificationChannels/<n>) of an SMS channel created and verified by the owner in the console. Empty means no SMS alerts."
  type        = string
  default     = ""

  validation {
    condition     = trimspace(var.alert_sms_channel_name) == "" || can(regex("^projects/[^/\\s]+/notificationChannels/[^/\\s]+$", trimspace(var.alert_sms_channel_name)))
    error_message = "alert_sms_channel_name must be empty or of the form projects/<id>/notificationChannels/<n>, with no internal whitespace (leading and trailing whitespace is ignored)."
  }
}

variable "alert_5xx_threshold" {
  description = "Number of 5xx responses within the window that opens an incident."
  type        = number
  default     = 2

  validation {
    condition     = var.alert_5xx_threshold >= 1 && var.alert_5xx_threshold == floor(var.alert_5xx_threshold)
    error_message = "alert_5xx_threshold must be a whole number >= 1."
  }
}

variable "alert_5xx_window_seconds" {
  description = "Rolling window in seconds (multiple of 60, at most 90000)."
  type        = number
  default     = 3600

  validation {
    condition     = var.alert_5xx_window_seconds >= 60 && var.alert_5xx_window_seconds <= 90000 && var.alert_5xx_window_seconds % 60 == 0
    error_message = "alert_5xx_window_seconds must be a multiple of 60 between 60 and 90000."
  }
}
