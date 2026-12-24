'use strict';
const {GenerateFP}=require('./afp.js');
console.info=()=>{};
const buf=require('fs').readFileSync(0);
if(buf.length!==96000)process.exit(2);
GenerateFP(new Float32Array(buf.buffer,buf.byteOffset,24000)).then(fp=>process.stdout.write(fp,()=>process.exit(0))).catch(()=>process.exit(1));
