// Claude Code statusLine adapter. Never log or copy the session, cwd, prompt or credentials.
'use strict';
const fs = require('node:fs'), path = require('node:path'), os = require('node:os');
const sha = s => require('node:crypto').createHash('sha256').update(s,'utf8').digest('hex').toUpperCase();
function parse(input, profile, now) {
  const acct = profile?.oauthAccount;
  const uid = acct?.accountUuid || acct?.emailAddress?.trim()?.toLowerCase();
  if (!uid || typeof uid !== 'string') return;
  const key = sha('claude|' + uid + '|' + (acct.organizationUuid || ''));
  const buckets = [];
  for (const [name, minutes] of [['five_hour',300],['seven_day',10080]]) {
    const w = input?.rate_limits?.[name];
    if (!w || !Number.isFinite(w.used_percentage) || w.used_percentage < 0 ||
        w.used_percentage > 100 || !Number.isSafeInteger(w.resets_at) ||
        w.resets_at <= 0 || w.resets_at > 253402300799) continue;
    buckets.push({minutes, used:w.used_percentage, reset:w.resets_at});
  }
  return buckets.length ? {key, checked:now, buckets} : undefined;
}
module.exports = parse;
if (require.main === module) {
  let status='Claude Code', tmp;
  try {
    const config = process.env.CLAUDE_CONFIG_DIR || path.join(os.homedir(),'.claude');
    const profile = path.join(config,'.claude.json');
    const file = fs.existsSync(profile) ? profile : path.join(os.homedir(),'.claude.json');
    const before = fs.statSync(file).mtimeMs;
    const input = JSON.parse(fs.readFileSync(0,'utf8'));
    const data = parse(input,JSON.parse(fs.readFileSync(file,'utf8')),Date.now());
    if (data && before===fs.statSync(file).mtimeMs && process.env.LOCALAPPDATA) {
      const dir=path.join(process.env.LOCALAPPDATA,'AI-Island','claude-plans');
      fs.mkdirSync(dir,{recursive:true});
      const target=path.join(dir,data.key+'.json');
      tmp=target+'.'+process.pid+'.tmp';
      fs.writeFileSync(tmp,JSON.stringify(data),{flag:'wx'});
      fs.renameSync(tmp,target);
      tmp=null;
      for (const b of data.buckets) if (b.reset*1000>data.checked)
        status+='  '+(b.minutes===300?'5h':'7d')+' '+Math.round(100-b.used)+'% left';
    }
  } catch { /* Unauthenticated/API-only sessions do not have subscription data. */ }
  finally { if(tmp)try{fs.unlinkSync(tmp);}catch{} }
  process.stdout.write(status+'\n');
}
