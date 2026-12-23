// Reads an owner-selected source ZIP in memory. Nothing is extracted to the host and nothing is run.
// The command that ran such a ZIP in Docker was removed when tests moved into CodingAssistant:
// see docs/qualification/SIMPLE_WEB_TEST_LISTS.md. The file keeps its name because other checks pin it.
import {createHash} from 'node:crypto';
import {inflateRawSync} from 'node:zlib';

const SAFE=/^(?:[A-Za-z0-9_-]+\/){0,3}[A-Za-z0-9_-]+\.(?:html|css|js|json)$/;
function fail(code){throw new Error(code);}
function sha(buffer){return createHash('sha256').update(buffer).digest('hex');}
function crc32(bytes){
  let crc=0xffffffff;
  for(const byte of bytes){
    crc^=byte;
    for(let i=0;i<8;i++)
      crc=crc&1?(crc>>>1)^0xedb88320:crc>>>1;
  }
  return (crc^0xffffffff)>>>0;
}
function within(buf,at,length){
  return Number.isSafeInteger(at)&&Number.isSafeInteger(length)&&at>=0&&
    length>=0&&at+length<=buf.length;
}
function u16(buf,offset){
  if(!within(buf,offset,2))fail('ZIP_TRUNCATED');
  return buf.readUInt16LE(offset);
}
function u32(buf,offset){
  if(!within(buf,offset,4))fail('ZIP_TRUNCATED');
  return buf.readUInt32LE(offset);
}
function nameOf(data){
  try{return new TextDecoder('utf-8',{fatal:true}).decode(data);}
  catch{fail('ZIP_INVALID_UTF8');}
}
export function parseTrustedStaticZip(buf){
  if(!Buffer.isBuffer(buf)||buf.length<22||buf.length>2*1024*1024)
    fail('ZIP_SIZE_INVALID');
  let end=-1;
  for(let i=buf.length-22;i>=Math.max(0,buf.length-65557);i--){
    if(u32(buf,i)===0x06054b50 && i+22+u16(buf,i+20)===buf.length){
      end=i;break;
    }
  }
  if(end<0)fail('ZIP_CENTRAL_DIRECTORY_MISSING');
  if(u16(buf,end+4)!==0||u16(buf,end+6)!==0||
     u16(buf,end+8)!==u16(buf,end+10))
    fail('ZIP_MULTIDISK_NOT_ALLOWED');
  const count=u16(buf,end+10),length=u32(buf,end+12);
  const start=u32(buf,end+16);
  if(count<1||count>12||start===0xffffffff||
     length===0xffffffff||!within(buf,start,length)||
     start+length>end)fail('ZIP_MANIFEST_INVALID');
  let cursor=start,total=0;const files=[],seen=new Set();
  for(let n=0;n<count;n++){
    if(!within(buf,cursor,46)||u32(buf,cursor)!==0x02014b50)
      fail('ZIP_ENTRY_INVALID');
    const flags=u16(buf,cursor+8),method=u16(buf,cursor+10);
    const crc=u32(buf,cursor+16),compressed=u32(buf,cursor+20);
    const plain=u32(buf,cursor+24);
    const nlen=u16(buf,cursor+28),elen=u16(buf,cursor+30);
    const comment=u16(buf,cursor+32),disk=u16(buf,cursor+34);
    const mode=(u32(buf,cursor+38)>>>16)&0xffff;
    const local=u32(buf,cursor+42);
    if(!within(buf,cursor+46,nlen+elen+comment) ||
      disk!==0||(flags&~(0x0800|0x0008))!==0 ||
      ![0,8].includes(method) || compressed>512000 ||
      plain<1||plain>65536||local>=start||local===0xffffffff)
      fail('ZIP_ENTRY_UNSUPPORTED');
    if(mode!==0 && (mode&0xf000)!==0 && (mode&0xf000)!==0x8000)
      fail('ZIP_NONREGULAR_ENTRY');
    const name=nameOf(buf.subarray(cursor+46,cursor+46+nlen));
    cursor+=46+nlen+elen+comment;
    if(!SAFE.test(name)||name.length>140||seen.has(name.toLowerCase())||
       name.split('/').some(part=>['node_modules','bin','obj','artifacts']
         .includes(part.toLowerCase())))
      fail('ZIP_UNSAFE_OR_DUPLICATE_PATH');
    seen.add(name.toLowerCase());
    if(u32(buf,local)!==0x04034b50||
       u16(buf,local+8)!==method||
       u16(buf,local+6)!==flags)fail('ZIP_HEADER_MISMATCH');
    const lname=u16(buf,local+26),lextra=u16(buf,local+28);
    if(!within(buf,local+30,lname+lextra) ||
       nameOf(buf.subarray(local+30,local+30+lname))!==name)
      fail('ZIP_HEADER_MISMATCH');
    const offset=local+30+lname+lextra;
    if(!within(buf,offset,compressed)||offset+compressed>start)
      fail('ZIP_PAYLOAD_OUT_OF_BOUNDS');
    let value;
    try{
      value=method===0?buf.subarray(offset,offset+compressed):
        inflateRawSync(buf.subarray(offset,offset+compressed),{
          maxOutputLength:65537,
        });
    }catch{fail('ZIP_DECOMPRESSION_FAILED');}
    if(value.length!==plain||crc32(value)!==crc)
      fail('ZIP_CHECKSUM_FAILED');
    total+=value.length;
    if(total>160000)fail('ZIP_TOTAL_SOURCE_EXCEEDED');
    const content=nameOf(value);
    if(content.includes('\0')||content.length<4)
      fail('ZIP_SOURCE_INVALID');
    files.push({path:name,content,sha256:sha(value)});
  }
  if(cursor!==start+length||!seen.has('index.html'))
    fail('ZIP_ENTRYPOINT_OR_DIRECTORY_INVALID');
  return files.sort((a,b)=>a.path.localeCompare(b.path,'en'));
}
