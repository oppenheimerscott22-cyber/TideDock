const test=require('node:test'),assert=require('node:assert/strict');
const records=[];
const mockCloud={database:()=>({collection:()=>({
  where(q){let data=records.filter(r=>Object.keys(q).every(k=>r[k]===q[k]));return {orderBy(){return this},limit(n){data=data.slice(0,n);return this},async get(){return {data}}}},
  async add(t){if(records.some(r=>r._id===t._id))throw Error();records.push(t)}
})})};
const {run}=require('./functions/tideTickets');
const key='a'.repeat(64);
const call=(q)=>run({httpMethod:'POST',body:JSON.stringify({key,...q})},mockCloud.database().collection());
test('submit, duplicate protection, isolation, progress and reply',async()=>{
 const ticket={action:'create',requestId:'1'.repeat(32),title:'test',details:'test',area:'测试',steps:'',version:'1.0.4',status:'已解决'};
 const a=await call(ticket);assert.equal(a.statusCode,201);assert.equal(a.isBase64Encoded,false);
 assert.equal(records[0].status,'待受理');assert.equal((await call(ticket)).statusCode,200);assert.equal(records.length,1);
 assert.equal((await call({...ticket,key:''})).statusCode,401);
 assert.equal((await call({...ticket,title:''})).statusCode,400);
 assert.deepEqual(JSON.parse((await call({key:'b'.repeat(64),action:'list'})).body).tickets,[]);
 records[0].status='处理中';records[0].answer='已复现';
 const list=(await call({action:'list'})).body;assert(!list.includes('owner')&&!list.includes(key));
 assert.equal(JSON.parse(list).tickets[0].answer,'已复现');assert.equal(JSON.parse(list).tickets[0].status,'处理中');
});
