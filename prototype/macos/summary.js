// Résumé Markdown du journal de la sonde : osascript -l JavaScript summary.js <probe.jsonl> <sent.tsv>
// JavaScript for Automation (présent sur tout macOS) : pas de jq ni de python à installer.
ObjC.import('Foundation');

function read(path) {
  const s = $.NSString.stringWithContentsOfFileEncodingError(path, $.NSUTF8StringEncoding, null);
  return s.isNil() ? '' : s.js;
}

function caseOf(url) {
  const m = /[?&]case=([^&]+)/.exec(url || '');
  return m ? m[1] : '?';
}

function elapsed(from, to) {
  return typeof from === 'number' && typeof to === 'number' && from > 0 && to > 0 ? Math.round(to - from) + ' ms' : '—';
}

function processLabel(p) {
  const base = (p.path || p.name || '?').split('/').pop();
  return base + ' (' + p.pid + (p.bundleId ? ', ' + p.bundleId : '') + ')';
}

function run(argv) {
  const records = read(argv[0]).split('\n').filter(l => l.trim()).map(l => {
    try { return JSON.parse(l); } catch (e) { return null; }
  }).filter(r => r);
  const sent = {};
  read(argv[1]).split('\n').forEach(l => {
    const p = l.split('\t');
    if (p.length === 2) sent[p[0]] = Number(p[1]);
  });
  const launches = {};
  records.filter(r => r.kind === 'launch').forEach(r => { launches[r.pid] = r; });

  const out = [
    '### Événements reçus',
    '',
    '| Cas | PID sonde | n° | URL dans l\'événement | Expéditeur (keySenderPIDAttr) puis ses parents | from | Envoi → exec | Exec → Main | Main → événement | Envoi → événement | Envoi → navigateur |',
    '|---|---|---|---|---|---|---|---|---|---|---|',
  ];
  records.filter(r => r.kind === 'event').forEach(e => {
    const c = caseOf(e.urls[0]);
    const t0 = sent[c];
    const launch = launches[e.pid] || {};
    const cold = e.index === 1;
    const chain = (e.senderChain || []).map(processLabel).join(' ← ') || '—';
    const from = e.from ? e.from.type + ' ' + e.from.int32 : '—';
    const fwd = e.forward && e.forward[0] ? e.forward[0].startedUnixMs : 0;
    out.push('| ' + [
      c,
      e.pid,
      e.index,
      e.urls.length,
      chain,
      from,
      cold ? elapsed(t0, launch.execUnixMs) : 'résident',
      cold ? elapsed(launch.execUnixMs, launch.mainUnixMs) : '—',
      cold ? elapsed(launch.mainUnixMs, e.eventUnixMs) : '—',
      elapsed(t0, e.eventUnixMs),
      elapsed(t0, fwd),
    ].join(' | ') + ' |');
  });

  out.push('', '### Lancements de la sonde', '', '| PID | Parent | Résident |', '|---|---|---|');
  Object.keys(launches).forEach(pid => {
    const l = launches[pid];
    out.push('| ' + pid + ' | ' + (l.parentPath || '?') + ' (' + l.parentPid + ') | ' + l.resident + ' |');
  });
  out.push('', '« Envoi » : juste avant la commande open / osascript (inclut son propre démarrage, comme un clic inclut l\'appel à LaunchServices).');
  return out.join('\n');
}
