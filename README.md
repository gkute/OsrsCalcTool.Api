# OsrsCalcTool.Api

A .NET 10 Web API providing OSRS Grand Exchange pricing, hiscores, and item data.

## Development

```bash
dotnet run --project OsrsCalcTool.Api
```

API will be available at `https://localhost:7xxx`. Scalar API reference is available at `/scalar` in development.

## Building

```bash
dotnet build
dotnet publish -c Release
```

## Alerting

Cloud Monitoring alerts when `osrs-api` returns N or more 5xx responses within a rolling window (defaults: 2 in 60 minutes). 4xx responses never alert. Alerts go to a text message (SMS), to Discord, or to both. Alerting is defined in `infra/monitoring.tf` and is disabled until `ALERT_SMS_CHANNEL_NAME` (variable) or `DISCORD_WEBHOOK_URL` (secret) is set on the GitHub `production` environment used by the deploy job. Either one works alone; with neither set the deploy creates nothing.

Discord is fed by a small relay: a Cloud Monitoring Pub/Sub notification channel publishes each incident to the `osrs-api-alerts` topic, and a push subscription reformats it (`infra/discord_relay_udf.js`) and posts it to the Discord webhook.

### Setup, in this order

1. **Roles first.** The deploy service account needs `roles/monitoring.editor` (SMS and Discord) and, for Discord only, `roles/pubsub.admin` (`roles/pubsub.editor` is not enough: it cannot set the topic's IAM policy). Grant them before setting the secret or variable, or every deploy fails with a 403. In Cloud Shell:

   ```bash
   gcloud projects add-iam-policy-binding oldschoolrunescapetool --member="serviceAccount:github-actions@oldschoolrunescapetool.iam.gserviceaccount.com" --role="roles/monitoring.editor" --condition=None
   gcloud projects add-iam-policy-binding oldschoolrunescapetool --member="serviceAccount:github-actions@oldschoolrunescapetool.iam.gserviceaccount.com" --role="roles/pubsub.admin" --condition=None
   ```

   This is the account stored in the `WIF_SERVICE_ACCOUNT` GitHub secret that the deploy workflow authenticates as. The same account also deploys the `osrs-calc-ui` repository, so the new roles apply to both pipelines.

   *Optional, Discord only:* create Google's Monitoring notification service agent up front. It should print `service-<PROJECT_NUMBER>@gcp-sa-monitoring-notification.iam.gserviceaccount.com`; if it prints a different account or fails, ignore it and continue. If the first deploy then fails on the publisher grant with "service account ... does not exist", re-running the deploy is expected (not verified) to clear it, because Google creates the agent when the first Pub/Sub notification channel is created. If it persists, check `GCP_PROJECT_NUMBER` in `.github/workflows/deploy.yml`.

   ```bash
   gcloud beta services identity create --service=monitoring.googleapis.com --project=oldschoolrunescapetool
   ```

   Monitoring (`monitoring.googleapis.com`) is enabled by default. The Pub/Sub API (`pubsub.googleapis.com`) is not on Google's enabled-by-default list and must be enabled for the Discord relay; it is enabled in the `oldschoolrunescapetool` project at the time of writing. To check, and to enable it if it is missing, in Cloud Shell:

   ```bash
   gcloud services list --enabled --project=oldschoolrunescapetool --filter="config.name=pubsub.googleapis.com"
   gcloud services enable pubsub.googleapis.com --project=oldschoolrunescapetool
   ```

   `manage_apis` does not manage either API.

2. **SMS channel (optional).** In the Cloud console go to Monitoring → Alerting → Edit notification channels → SMS → Add New, then send and enter the verification code. A channel is unusable until the phone confirms it. Find its resource name in Cloud Shell (the output has no phone number):

   ```bash
   gcloud beta monitoring channels list --project=oldschoolrunescapetool --filter='type="sms"' --format='table(name,displayName,verificationStatus)'
   ```

   Google says SMS is not fully reliable and recommends a second channel type as a backup, which is what Discord is for. Texts arrive at any hour, and each phone number is limited to 200 alert messages per 24 hours.

3. **Discord webhook (optional).** In the Discord client, open Server Settings → Integrations → Webhooks → New Webhook, pick the channel and copy the webhook URL (it normally starts with `https://discord.com/api/webhooks/`; `discordapp.com` and `canary.`/`ptb.` hosts are also accepted, but a URL with a query string or a trailing slash is rejected; this needs the Manage Webhooks permission). Paste it only into the GitHub secret, with no trailing space or newline.

4. **GitHub.** In Settings → Environments → `production`, add the variable `ALERT_SMS_CHANNEL_NAME` (the `projects/<PROJECT_ID>/notificationChannels/<ID>` name from step 2) and/or the secret `DISCORD_WEBHOOK_URL`.

5. **Deploy.** Run the "Deploy to Cloud Run" workflow from the Actions tab with `image_tag` set to the full commit SHA currently on `main` (the default `latest` works, but it creates a new Cloud Run revision pointing at the `latest` tag). The plan should show 5 new alerting resources to add for Discord (topic, channel, publisher grant, subscription, alert policy; SMS only: 1), and may list unrelated Cloud Run changes too, with the webhook URL shown as `(sensitive value)`. The next deploy should show no changes to these resources; if it shows a perpetual in-place diff on the subscription or channel, report it.

6. **Test the relay (required for Discord).** One link in the relay is inferred from Google's documented processing order and not documented end to end: the `Content-Type` attribute set by the transform has to become the HTTP header that Discord insists on. Prove it once after the first deploy. In the console open Pub/Sub → Topics → `osrs-api-alerts` → Messages → Publish message, paste the following as the message body and publish:

   ```json
   {"version":"1.2","incident":{"incident_id":"0.manualtest","state":"open","started_at":1797292800,"url":"https://console.cloud.google.com/monitoring/alerting?project=oldschoolrunescapetool","summary":"TEST ONLY - published by hand to check the Discord relay.","policy_name":"osrs-api: 5xx responses","condition_name":"osrs-api 5xx count over rolling window","severity":"Error","resource":{"type":"cloud_run_revision","labels":{"service_name":"osrs-api"}},"documentation":{"content":"Manual relay test.","mime_type":"text/markdown","subject":"TEST"}}}
   ```

   A Discord message starting "ALERT osrs-api: 5xx responses" should appear within seconds. If not, open Pub/Sub → Subscriptions → `osrs-api-alerts-discord` and check the push response codes and unacknowledged messages. If Discord rejects the pushes, unset `DISCORD_WEBHOOK_URL` and deploy (SMS keeps working); the subscription then needs a different delivery mechanism.

   This does not prove that Monitoring itself may publish to the topic (the grant is managed in Terraform, but a missing grant fails silently and shows only in the `notification_channel_events` log). To prove that and SMS, create a temporary alert policy (Cloud Run Revision → Request Count, above threshold 0, notifying the Discord and SMS channels), load the site once, expect a text and a Discord message within a few minutes, then delete the temporary policy. The real 5xx condition cannot be fired on demand, so treat the first real incident as the final confirmation.

### Turning it off

Delete the secret and/or variable in the `production` environment and run the deploy. The resources are destroyed, so the roles must still be in place. Only then delete the Discord webhook or the SMS channel.

### What breaks the deploy, and what fails silently

- Breaks the deploy (the job goes red and application deploys are blocked until fixed or unset): a malformed `DISCORD_WEBHOOK_URL` or `ALERT_SMS_CHANNEL_NAME` (the webhook value is not printed); an SMS channel that was deleted while still configured; the roles above removed; the Pub/Sub API not enabled (`SERVICE_DISABLED` / 403 at apply); a secret or variable set before the roles were granted.
- Fails silently (the deploy stays green but alerts are lost): a Discord webhook that was deleted or regenerated without updating the secret (Discord answers 404, Pub/Sub retries for an hour, then drops the message); Monitoring not allowed to publish to the topic; a relay that Discord rejects (for example a wrong `Content-Type`), which only the required relay test in step 6 catches.

Notes:

- An incident opens once per burst of errors. The rolling sum stays above the threshold for up to one window after the last 5xx, and auto-close needs 30 more minutes without data, so the incident stays open for roughly the window plus 30 minutes (about 90 minutes with the defaults). Further errors during that time do not send another notification.
- The Discord webhook URL is stored in plain text in the OpenTofu state in the GCS bucket and in the saved plan on the runner, and anyone with project Viewer access can read it on the subscription. It is redacted in plan output and never exposed as an output. Anyone holding it can post to that Discord channel: if it leaks, delete the webhook in Discord, create a new one, update the secret and redeploy. Never put it in a committed tfvars file. The phone number is not in the repository, GitHub or the state.
- Cloud Monitoring alerting is free today; Google has announced charging from no sooner than 1 September 2027 (about 0.37 USD a month for this one policy).
- The relay's formatting is covered by `infra/tests/discord_relay_udf.test.js` (run in the Infra Checks workflow, or locally with `node infra/tests/discord_relay_udf.test.js`).

## AI Disclosure

This project was built with the assistance of AI (GitHub Copilot).
