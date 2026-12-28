'use strict';
const {createHash}=require('crypto');
const digest=s=>createHash('sha256').update(s).digest('hex');
const valid=(s,max,min=0)=>typeof s==='string' && s.trim().length>=min && s.length<=max && !s.includes('\0');
const response=(statusCode,data)=>({isBase64Encoded:false,statusCode,headers:{'Content-Type':'application/json; charset=utf-8','Cache-Control':'no-store'},body:JSON.stringify(data)});
const fail=(code,error)=>response(code,{error});
const view=({_id,area,title,details,steps,version,created,status,answer})=>({id:_id,area,title,details,steps,version,created,status,answer});
const gates=new Map();
function permit(id,max){
  const now=Date.now();
  if(gates.size>4096)for(const [k,v] of gates)if(now>=v.until)gates.delete(k);
  if(gates.size>8192)return false;
  let b=gates.get(id);
  if(!b || b.until<=now){b={n:0,until:now+60000};gates.set(id,b)}
  return ++b.n<=max;
}
async function run(e,table){
  if(e.httpMethod!=='POST')return fail(405,'post_required');
  if(typeof e.body!=='string'||e.body.length>16000)return fail(413,'size');
  let q;
  try{q=JSON.parse((e.isBase64Encoded===true||e.isBase64Encoded==='true')?Buffer.from(e.body,'base64').toString():e.body)}
  catch{return fail(400,'json')}
  if(!q || typeof q.key!=='string'|| !/^[a-f0-9]{64}$/.test(q.key))return fail(401,'identity');
  const owner=digest('device:'+q.key);
  const src=digest(String(e.requestContext?.identity?.sourceIp || e.requestContext?.sourceIp || 'gateway'));
  if(!permit('all'+src,100)||!permit(owner,30))return fail(429,'slow_down');
  if(q.action==='list'){
    const {data}=await table.where({owner}).orderBy('created','desc').limit(50).get();
    return response(200,{tickets:data.map(view)});
  }
  if(q.action!=='create'||typeof q.requestId!=='string'||!/^[a-f0-9]{32}$/.test(q.requestId)||
    !valid(q.title,60,1)||!valid(q.area,36,1)||!valid(q.version,32,1)||
    !valid(q.details,800,1)||!valid(q.steps,400))return fail(400,'invalid');
  const _id=digest(owner+':'+q.requestId).slice(0,24);
  const previous=async()=> (await table.where({_id,owner}).limit(1).get()).data[0];
  const existing=await previous();
  if(existing)return response(200,{ticket:view(existing)});
  if(!permit('new'+src,15)||!permit('new'+owner,4))return fail(429,'slow_down');
  const day=new Date(Date.now()+28800000).toISOString().slice(0,10);
  if((await table.where({owner,day}).limit(12).get()).data.length>=12)return fail(429,'daily_limit');
  const ticket={_id,owner,day,area:q.area,version:q.version,title:q.title.trim(),
     details:q.details.trim(),steps:q.steps.trim(),created:Date.now(),status:'待受理',answer:''};
  try{await table.add(ticket)}catch(err){
    const saved=await previous();
    if(!saved)throw err;
    return response(200,{ticket:view(saved)});
  }
  return response(201,{ticket:view(ticket)});
}
exports.run=run;
let table;
exports.main=async (event,context)=>{
  try{
    if(!table){
      const cloud=require('@cloudbase/node-sdk');
      const db=cloud.init({env:cloud.SYMBOL_CURRENT_ENV}).rdb();
      const from=()=>db.from('tide_private_tickets');
      const checked=async q=>{
        const {data,error}=await q;
        if(error)throw Error(String(error.code||'db'));
        return {data};
      };
      table={
        where(filter){
          let q=from().select('*');
          for(const [name,value] of Object.entries(filter))q=q.eq(name,value);
          return {
            limit(n){q=q.limit(n);return this},
            orderBy(name){q=q.order(name,{ascending:false});return this},
            get(){return checked(q)}
          };
        },
        add(row){return checked(from().insert(row))}
      };
    }
    // CloudBase v2 event functions receive the JSON body, not an HTTP envelope.
    return await run({httpMethod:'POST',body:JSON.stringify(event||{})},table);
  }catch(err){console.error('ticket db',/^[a-z0-9_]{1,16}$/i.test(err.message)?err.message:'unavailable');return fail(503,'unavailable')}
};
