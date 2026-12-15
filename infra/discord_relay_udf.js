// Pub/Sub Single Message Transform (JavaScript UDF) for the osrs-api alert relay.
// Input:  message.data = Cloud Monitoring incident JSON (schema version 1.2), as a string.
// Output: message.data = Discord webhook JSON; attributes = { Content-Type } so the
//         unwrapped push carries the header Discord requires.
// Rules:  never throw (the message would be retried, then dropped) and never return
//         null (the message would be silently discarded). ES5 only: the runtime's
//         ECMAScript level is not documented. ASCII only. Must stay under 20 KB.
//         Covered by tests/discord_relay_udf.test.js.
function discordRelay(message, metadata) {
  var LIMIT = 1900; // Discord rejects content longer than 2000 characters.
  var FALLBACK = 'Cloud Monitoring sent an alert for osrs-api, but the relay could not format it. Open Monitoring > Alerting in the Google Cloud console.';

  // Replaces lone surrogates, which would not survive UTF-8 encoding of the body.
  function clean(s) {
    var out = '';
    for (var i = 0; i < s.length; i++) {
      var c = s.charCodeAt(i);
      if (c >= 0xD800 && c <= 0xDBFF) {
        var next = i + 1 < s.length ? s.charCodeAt(i + 1) : 0;
        if (next >= 0xDC00 && next <= 0xDFFF) {
          out += s.charAt(i) + s.charAt(i + 1);
          i++;
        } else {
          out += '?';
        }
      } else if (c >= 0xDC00 && c <= 0xDFFF) {
        out += '?';
      } else {
        out += s.charAt(i);
      }
    }
    return out;
  }

  function clip(s, max) {
    if (s.length <= max) { return s; }
    var cut = s.substring(0, max - 3);
    var last = cut.charCodeAt(cut.length - 1);
    // Do not leave half of a surrogate pair at the cut.
    if (last >= 0xD800 && last <= 0xDBFF) { cut = cut.substring(0, cut.length - 1); }
    return cut + '...';
  }

  function text(value, max) {
    if (value === null || value === undefined || typeof value === 'object') { return ''; }
    // Cut first so a huge field is never walked in full (the UDF has a 500 ms limit).
    // The cut may split a surrogate pair; clean() then turns the stray half into '?'
    // and clip() trims again, so the result is still safe.
    return clip(clean(String(value).substring(0, max + 1)), max);
  }

  // Accepts epoch seconds as a number or a digit string (milliseconds are tolerated).
  function when(value) {
    var seconds = value;
    if (typeof seconds === 'string' && /^[0-9]{1,15}$/.test(seconds)) { seconds = Number(seconds); }
    if (typeof seconds !== 'number' || !isFinite(seconds) || seconds <= 0) { return ''; }
    if (seconds > 100000000000) { seconds = seconds / 1000; }
    if (seconds > 100000000000) { return ''; }
    var n = Math.floor(seconds);
    // Discord renders this in each reader's own time zone.
    return '<t:' + n + ':F> (<t:' + n + ':R>)';
  }

  function build(raw) {
    var parsed = null;
    if (typeof raw === 'string') {
      try { parsed = JSON.parse(raw); } catch (e) { parsed = null; }
    }
    var incident = (parsed && typeof parsed === 'object') ? parsed.incident : null;
    if (!incident || typeof incident !== 'object') {
      return '**Cloud Monitoring notification** (format not recognised)\n' + text(raw, 1500);
    }

    var state = text(incident.state, 20).toLowerCase();
    var ended = when(incident.ended_at);
    // A missing state with an end time is treated as closed.
    var closed = state === 'closed' || (state === '' && ended !== '');
    var lines = [];
    lines.push((closed ? '**RESOLVED**' : '**ALERT**') + ' ' + (text(incident.policy_name, 200) || 'Cloud Monitoring alert'));

    var resource = incident.resource;
    var labels = (resource && typeof resource === 'object') ? resource.labels : null;
    var service = (labels && typeof labels === 'object') ? text(labels.service_name, 100) : '';
    if (service) { lines.push('Service: ' + service); }

    var condition = text(incident.condition_name, 200);
    if (condition) { lines.push('Condition: ' + condition); }

    var severity = text(incident.severity, 40);
    if (severity) { lines.push('Severity: ' + severity); }

    var started = when(incident.started_at);
    if (started) { lines.push('Started: ' + started); }

    if (closed && ended) { lines.push('Ended: ' + ended); }

    // Link before the long fields so truncation never cuts it. <...> suppresses the preview.
    var url = (typeof incident.url === 'string' && incident.url.length <= 500) ? incident.url : '';
    if (/^https:\/\/[^\s<>]+$/.test(url)) {
      lines.push('Incident: <' + url + '>');
    }

    var summary = text(incident.summary, 700);
    if (summary) { lines.push('Summary: ' + summary); }

    var doc = incident.documentation;
    var notes = (doc && typeof doc === 'object') ? text(doc.content, 500) : '';
    if (notes) { lines.push('Notes: ' + notes); }

    return lines.join('\n');
  }

  var content = '';
  try { content = build(message ? message.data : undefined); } catch (e) { content = ''; }
  if (typeof content !== 'string' || content.length === 0) { content = FALLBACK; }
  content = clip(content, LIMIT);

  var body;
  try {
    // allowed_mentions.parse = [] stops any @everyone/@here/role text from pinging.
    body = JSON.stringify({ content: content, allowed_mentions: { parse: [] } });
  } catch (e2) {
    body = '{"content":"Cloud Monitoring alert for osrs-api (formatting failed).","allowed_mentions":{"parse":[]}}';
  }

  if (!message || typeof message !== 'object') { message = {}; }
  message.data = body;
  message.attributes = { 'Content-Type': 'application/json' };
  return message;
}
