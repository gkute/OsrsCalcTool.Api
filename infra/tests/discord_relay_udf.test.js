'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

const file = path.join(__dirname, '..', 'discord_relay_udf.js');
const code = fs.readFileSync(file, 'utf8');

assert.ok(Buffer.byteLength(code, 'utf8') < 20000, 'UDF must stay under the 20 KB Pub/Sub limit');
assert.ok(/^[\x09\x0A\x0D\x20-\x7E]*$/.test(code), 'UDF source must be plain ASCII');
assert.ok(!/\r/.test(code), 'UDF source must use LF line endings');

// Lexical ES5 guard: running the code cannot reveal ES2015+ syntax, so scan the
// source after removing comments and string literals (the UDF legitimately uses
// the string '...' as an ellipsis).
// This guard is a heuristic, not a parser. It does not parse regular-expression
// literals (a quote character inside one could hide later code from the scan)
// and it does not detect destructuring, default parameters, for...of or
// shorthand methods. Keep regex literals in the UDF free of quote characters.
function stripCommentsAndStrings(src) {
  let out = '';
  let i = 0;
  while (i < src.length) {
    const ch = src[i];
    if (ch === '/' && src[i + 1] === '/') {
      while (i < src.length && src[i] !== '\n') { i++; }
    } else if (ch === '/' && src[i + 1] === '*') {
      i += 2;
      while (i < src.length && !(src[i] === '*' && src[i + 1] === '/')) { i++; }
      i += 2;
    } else if (ch === '\'' || ch === '"') {
      i++;
      while (i < src.length && src[i] !== ch) { i += src[i] === '\\' ? 2 : 1; }
      i++;
      out += '""';
    } else {
      out += ch;
      i++;
    }
  }
  return out;
}
const NOT_ES5 = [
  ['arrow function', /=>/], ['template literal', /`/], ['let declaration', /\blet\s/],
  ['const declaration', /\bconst\s/], ['class', /\bclass\s/], ['optional chaining', /\?\./],
  ['nullish coalescing', /\?\?/], ['spread/rest', /\.\.\./], ['includes()', /\.includes\(/],
  ['startsWith()', /\.startsWith\(/], ['endsWith()', /\.endsWith\(/], ['padStart()', /\.padStart\(/],
  ['Object.assign()', /\bObject\.assign\(/], ['Array.from()', /\bArray\.from\(/],
];
function es5Violations(src) {
  const stripped = stripCommentsAndStrings(src);
  return NOT_ES5.filter((rule) => rule[1].test(stripped)).map((rule) => rule[0]);
}
assert.deepEqual(es5Violations(code), [], 'UDF must stay ES5-only');
// The guard itself must catch each construct (and ignore strings and comments).
for (const rule of NOT_ES5) {
  const sample = {
    'arrow function': 'var f = (a) => a;', 'template literal': 'var s = `x`;', 'let declaration': 'let a = 1;',
    'const declaration': 'const a = 1;', 'class': 'class A {}', 'optional chaining': 'var a = b?.c;',
    'nullish coalescing': 'var a = b ?? c;', 'spread/rest': 'f(...args);', 'includes()': 'a.includes(1);',
    'startsWith()': 'a.startsWith(1);', 'endsWith()': 'a.endsWith(1);', 'padStart()': 'a.padStart(2);',
    'Object.assign()': 'Object.assign({}, a);', 'Array.from()': 'Array.from(a);',
  }[rule[0]];
  assert.deepEqual(es5Violations(sample), [rule[0]], 'guard must flag: ' + rule[0]);
}
assert.deepEqual(es5Violations('var a = \'...\' + "=>" + \'it\\\'s `x`\'; // let x = () => 1\n/* const y */'), []);

// Empty context = ECMAScript built-ins only (no require, console, Buffer, fetch),
// which approximates the Pub/Sub UDF runtime.
const discordRelay = vm.runInNewContext(code + '\n;discordRelay;', {}, { filename: file });

function run(message) {
  const out = discordRelay(message, { message_id: '1', publish_time: '2026-01-01T00:00:00Z' });
  assert.ok(out, 'must never return null: that silently drops the alert');
  assert.equal(typeof out.data, 'string');
  const body = JSON.parse(out.data);
  assert.equal(typeof body.content, 'string');
  assert.ok(body.content.length > 0 && body.content.length <= 2000, 'content must be 1..2000 chars');
  assert.deepEqual(body.allowed_mentions, { parse: [] });
  assert.deepEqual(Object.keys(out.attributes), ['Content-Type']);
  assert.equal(out.attributes['Content-Type'], 'application/json');
  // The body must survive UTF-8 encoding unchanged (no lone surrogates).
  assert.equal(Buffer.from(out.data, 'utf8').toString('utf8'), out.data);
  return body.content;
}
const data = (obj) => ({ data: JSON.stringify(obj), attributes: { stray: 'x' } });

const incident = {
  incident_id: '0.abc', state: 'open', started_at: 1797292800, ended_at: null,
  url: 'https://console.cloud.google.com/monitoring/alerting/incidents/0.abc?project=p',
  summary: 'Request count is above the threshold of 1 with a value of 3.',
  policy_name: 'osrs-api: 5xx responses', condition_name: 'osrs-api 5xx count over rolling window',
  severity: 'Error', resource: { type: 'cloud_run_revision', labels: { service_name: 'osrs-api' } },
  documentation: { content: 'osrs-api returned 2+ 5xx responses within 60 minutes.', mime_type: 'text/markdown', subject: 's' },
};

// Open incident
let c = run(data({ version: '1.2', incident }));
assert.ok(c.startsWith('**ALERT** osrs-api: 5xx responses'));
assert.ok(c.includes('Service: osrs-api'));
assert.ok(c.includes('<t:1797292800:F>'));
assert.ok(c.includes('Incident: <https://console.cloud.google.com/'));
assert.ok(c.includes('Summary: Request count'));
assert.ok(c.includes('Notes: osrs-api returned'));
assert.ok(!c.includes('Ended:'));

// The old attributes are replaced, not merged
const replaced = discordRelay(data({ incident }), {});
assert.equal(replaced.attributes.stray, undefined);

// Closed incident
c = run(data({ version: '1.2', incident: Object.assign({}, incident, { state: 'closed', ended_at: 1797296400 }) }));
assert.ok(c.startsWith('**RESOLVED**'));
assert.ok(c.includes('Ended: <t:1797296400:F>'));

// State is case-insensitive; missing state with an end time counts as closed
assert.ok(run(data({ incident: Object.assign({}, incident, { state: 'CLOSED', ended_at: 1797296400 }) })).startsWith('**RESOLVED**'));
assert.ok(run(data({ incident: Object.assign({}, incident, { state: undefined, ended_at: 1797296400 }) })).startsWith('**RESOLVED**'));
assert.ok(run(data({ incident: Object.assign({}, incident, { state: undefined }) })).startsWith('**ALERT**'));
// An unknown state is treated as an open alert, and an open incident never shows an end time
c = run(data({ incident: Object.assign({}, incident, { state: 'weird', ended_at: 1797296400 }) }));
assert.ok(c.startsWith('**ALERT**') && !c.includes('Ended:'));

// Timestamps: numeric string, milliseconds, zero, negative, NaN-like, huge
assert.ok(run(data({ incident: Object.assign({}, incident, { started_at: '1797292800' }) })).includes('<t:1797292800:F>'));
assert.ok(run(data({ incident: Object.assign({}, incident, { started_at: 1797292800123 }) })).includes('<t:1797292800:F>'));
for (const bad of [0, -5, 'soon', '', null, 1e308, {}, [], true]) {
  assert.ok(!run(data({ incident: Object.assign({}, incident, { started_at: bad }) })).includes('Started:'));
}

// Oversized fields are truncated and the link survives
c = run(data({ incident: Object.assign({}, incident, { summary: 'x'.repeat(50000), documentation: { content: 'y'.repeat(50000) } }) }));
assert.ok(c.length <= 1900);
assert.ok(c.includes('Incident: <https://'));

// Every field at its maximum, with Markdown, still fits and keeps the link
c = run(data({
  incident: {
    state: 'open', started_at: 1797292800, url: 'https://console.cloud.google.com/' + 'u'.repeat(450),
    policy_name: 'p'.repeat(5000), condition_name: 'c'.repeat(5000), severity: 's'.repeat(5000),
    resource: { labels: { service_name: 'n'.repeat(5000) } }, summary: '*'.repeat(5000),
    documentation: { content: '```\n' + '`code` _x_ **y** [l](http://e) '.repeat(500) },
  },
}));
assert.ok(c.length <= 1900);
assert.ok(c.includes('Incident: <https://'));

// Multi-paragraph Markdown documentation, as the real policy sends it
c = run(data({
  incident: Object.assign({}, incident, {
    documentation: { content: 'osrs-api returned 2+ 5xx responses within 60 minutes.\n\nLogs Explorer query: `resource.type="cloud_run_revision" httpRequest.status>=500`\n\nA 502 on /api/prices/* means the upstream feed failed.', mime_type: 'text/markdown' },
  }),
}));
assert.ok(c.includes('Logs Explorer query'));

// Mentions are neutralised by allowed_mentions (asserted in run)
run(data({ incident: Object.assign({}, incident, { summary: '@everyone @here <@&123>' }) }));

// Control characters, quotes and backslashes in text still give valid JSON
run(data({ incident: Object.assign({}, incident, { summary: 'a"b\\c\u0000\u001f \n\t' }) }));

// Truncation must not split a surrogate pair
c = run({ data: 'z'.repeat(1496) + '😀' + 'q'.repeat(100) });
assert.ok(!/[\uD800-\uDBFF]$/.test(c.replace(/\.\.\.$/, '')));
// A valid pair is preserved; lone surrogates are replaced
assert.ok(run(data({ incident: Object.assign({}, incident, { summary: 'ok 😀' }) })).includes('😀'));
assert.ok(run(data({ incident: Object.assign({}, incident, { summary: 'bad \uD83D end' }) })).includes('bad ? end'));
assert.ok(run(data({ incident: Object.assign({}, incident, { summary: 'bad \uDE00 end' }) })).includes('bad ? end'));

// Links that are not plain https URLs are dropped
for (const url of ['javascript:alert(1)', 'http://example.com/x', 'https://a b', 'https://a>b', 'https://a\nb', 'https://', 42, null, 'https://x/' + 'u'.repeat(600)]) {
  assert.ok(!run(data({ incident: Object.assign({}, incident, { url }) })).includes('Incident:'), 'link must be dropped: ' + String(url).slice(0, 30));
}

// Missing pieces: no incident fields at all, partial incidents
c = run(data({ incident: {} }));
assert.ok(c.startsWith('**ALERT** Cloud Monitoring alert'));
c = run(data({ incident: { resource: { labels: null }, documentation: null } }));
assert.ok(c.startsWith('**ALERT**'));

// Hostile or unexpected input: never throws, always yields a postable message
const weird = [
  { data: 'not json' }, { data: '' }, { data: 'null' }, { data: '123' }, { data: '[]' }, { data: '"str"' },
  { data: '{}' }, { data: '{"incident":null}' }, { data: '{"incident":"x"}' }, { data: '{"incident":[]}' }, { data: '{"incident":{}}' },
  { data: JSON.stringify({ incident: { state: 5, started_at: 'soon', url: 'javascript:alert(1)', resource: 'r', documentation: [1], summary: { a: 1 } } }) },
  { data: undefined }, { data: null }, { data: 42 }, { data: {} }, { data: 'x'.repeat(10000000) }, {}, null, undefined, 'string', 7, [], true,
];
for (const m of weird) { run(m); }
assert.ok(run({ data: '{}' }).includes('format not recognised'));
assert.ok(run({ data: 'x'.repeat(10000) }).length <= 1900);
assert.ok(!run({ data: JSON.stringify({ incident: { url: 'javascript:alert(1)' } }) }).includes('Incident:'));

// A huge field or payload must be handled well inside the 500 ms UDF limit
// (exceeding it drops the alert). The bound is loose to avoid flaking on slow CI.
function elapsedMs(message) {
  const start = process.hrtime.bigint();
  run(message);
  return Number(process.hrtime.bigint() - start) / 1e6;
}
const huge = 'x'.repeat(10000000);
const hugeSummaryMs = elapsedMs(data({ incident: Object.assign({}, incident, { summary: huge }) }));
const hugeRawMs = elapsedMs({ data: huge });
assert.ok(hugeSummaryMs < 250, '10 MB summary took ' + hugeSummaryMs + ' ms');
assert.ok(hugeRawMs < 250, '10 MB non-JSON data took ' + hugeRawMs + ' ms');
// A surrogate pair split by the early cut still yields safe output
c = run(data({ incident: Object.assign({}, incident, { summary: 'a'.repeat(699) + '😀' + 'b'.repeat(1000) }) }));
assert.ok(!/[\uD800-\uDFFF]/.test(c));
c = run(data({ incident: Object.assign({}, incident, { summary: 'a'.repeat(696) + '😀' }) }));
assert.ok(c.includes('😀'));

// Deeply nested input must not crash the relay
let deep = '1';
for (let i = 0; i < 5000; i++) { deep = '[' + deep + ']'; }
run({ data: deep });

console.log('discord_relay_udf: all tests passed');
