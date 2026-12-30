// Exercise the installed adapter with isolated synthetic accounts; never touch a real profile.
'use strict';
const fs=require('node:fs'), os=require('node:os'), path=require('node:path');
const assert=require('node:assert/strict'), {spawnSync}=require('node:child_process');
const root=fs.mkdtempSync(path.join(os.tmpdir(),'plan-adapter-'));
const config=path.join(root,'.claude.json'), parent=path.join(root,'AI-Island'), out=path.join(parent,'claude-plans');
const adapter=process.argv[2] || path.resolve(__dirname,'../Island/tools/claude-plan.cjs');
const run=(org,used)=>{
  fs.writeFileSync(config,JSON.stringify({oauthAccount:{accountUuid:'unit-user',organizationUuid:org}}));
  const resets_at=Math.floor(Date.now()/1000)+3600;
  const input=JSON.stringify({cwd:'not-for-export',session_id:'not-for-export',rate_limits:{
    five_hour:{used_percentage:used,resets_at},seven_day:{used_percentage:used,resets_at:resets_at+86400}}});
  const child=spawnSync(process.execPath,[adapter],{env:{...process.env,LOCALAPPDATA:root,CLAUDE_CONFIG_DIR:root},input,encoding:'utf8',timeout:5000});
  assert.equal(child.status,0);
  return child.stdout;
};
try {
  assert.equal(run('first',null).trim(),'Claude Code');
  assert(!fs.existsSync(out));
  assert.match(run('first',90),/5h 10% left/);
  assert.match(run('second',0),/7d 100% left/);
  assert.match(run('first',100),/5h 0% left/);
  const files=fs.readdirSync(out);
  assert.equal(files.length,2);
  const samples=files.map(f=>{
    assert.match(f,/^[0-9A-F]{64}\.json$/);
    const text=fs.readFileSync(path.join(out,f),'utf8');
    assert.doesNotMatch(text,/not-for-export|unit-user|first|second/i);
    const sample=JSON.parse(text);
    assert.equal(f,sample.key+'.json');
    assert.deepEqual(Object.keys(sample).sort(),['buckets','checked','key']);
    assert.deepEqual(sample.buckets.map(b=>b.minutes),[300,10080]);
    return sample.buckets[0].used;
  });
  assert.deepEqual(samples.sort(),[0,100]);
  console.log('PASS: Claude Code isolated statusLine, org switch, overwrite, missing data, no context');
} finally {
  if(fs.existsSync(out)){
    for(const n of fs.readdirSync(out))if(/^[A-F0-9]{64}\.json$/.test(n))fs.unlinkSync(path.join(out,n));
    fs.rmdirSync(out);
  }
  if(fs.existsSync(parent))fs.rmdirSync(parent);
  if(fs.existsSync(config))fs.unlinkSync(config);
  fs.rmdirSync(root);
}
