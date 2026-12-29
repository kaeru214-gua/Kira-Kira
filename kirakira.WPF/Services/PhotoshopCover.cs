#nullable enable
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace kirakira.WPF.Services
{
    // Only read raster pixels. Never launch Photoshop, load a linked smart object,
    // or run any scripts from a supplied template. PSD/PSB layout reference:
    // https://www.adobe.com/devnet-apps/photoshop/fileformatashtml/
    internal sealed class PhotoshopCover
    {
        const int MaxPixels=24000000;
        sealed class Layer
        {
            public int X,Y,W,H,Opacity;
            public bool Visible;
            public string Name="";
            public readonly List<(int Id,int Bytes)> Channels=new();
            public byte[] Pixels=Array.Empty<byte>();
        }
        readonly List<Layer> layers=new();
        readonly BinaryReader input;
        readonly bool large;
        readonly int width,height;
        byte[]? merged;
        public string[] Names=>layers.Select(x=>x.Name).ToArray();
        public bool[] Visible=>layers.Select(x=>x.Visible).ToArray();
        public bool HasComposite=>merged!=null;
        public bool Editable {get;private set;}
        long Pos=>input.BaseStream.Position;
        int U16()=>input.ReadByte()*256+input.ReadByte();
        int I16()=>unchecked((short)U16());
        int I32()=>unchecked((U16()<<16)|U16());
        int Len(bool wide=false){
            if(wide && large && I32()!=0)throw Invalid();
            int n=I32();
            return n>=0?n:throw Invalid();
        }
        long End(int n)=>n<0 || n>input.BaseStream.Length-Pos?throw Invalid():Pos+n;
        void Skip(int n)=>input.BaseStream.Position=End(n);
        string Code()=>Encoding.ASCII.GetString(input.ReadBytes(4));
        static InvalidDataException Invalid()=>new InvalidDataException("无法读取此 PS 模板，请保存为兼容的 8 位 RGB 文件，或导出 PNG。");

        internal static PhotoshopCover Open(string path){
            using var stream=File.OpenRead(path);
            if(stream.Length>512L*1024*1024)throw new InvalidDataException("PS 模板超过 512 MB，请缩小画布或导出 PNG。");
            using var reader=new BinaryReader(stream);
            return new PhotoshopCover(reader);
        }
        PhotoshopCover(BinaryReader reader){
            input=reader;
            if(Code()!="8BPS")throw Invalid();
            int version=U16();
            if(version!=1 && version!=2)throw Invalid();
            large=version==2;
            Skip(6);
            int channels=U16();height=I32();width=I32();
            if(channels<3 || channels>56 || height<=0 || width<=0 || height>16384 || width>16384 ||
               (long)height*width>MaxPixels || U16()!=8 || U16()!=3)throw Invalid();
            Skip(Len());Skip(Len());
            int size=Len(true);
            var end=End(size);
            bool alpha=false;
            if(size>0){
                try{
                    int length=Len(true);
                    long limit=End(length);
                    if(limit>end)throw Invalid();
                    if(length>0){
                        int count=I16();alpha=count<0;
                        if(Math.Abs(count)>128)throw Invalid();
                        long area=0;
                        for(int i=0;i<Math.Abs(count);i++){
                            var layer=Record();
                            area+=(long)layer.W*layer.H;
                            if(area>32000000 || Pos>limit)throw Invalid();
                            layers.Add(layer);
                        }
                        foreach(var layer in layers){
                            layer.Pixels=new byte[layer.W*layer.H*4];
                            if(!layer.Channels.Any(c=>c.Id==-1))
                                for(int j=3;j<layer.Pixels.Length;j+=4)layer.Pixels[j]=255;
                            foreach(var c in layer.Channels){
                                long next=End(c.Bytes);
                                if(next>limit)throw Invalid();
                                if(layer.Pixels.Length>0 && c.Id>=-1 && c.Id<=2){
                                    int compression=U16();
                                    Channel(layer.Pixels,layer.W,layer.H,c.Id==-1?3:2-c.Id,Lengths(compression,layer.H),0);
                                    if(Pos>next)throw Invalid();
                                }
                                reader.BaseStream.Position=next;
                            }
                            if(layer.Opacity<255)for(int j=3;j<layer.Pixels.Length;j+=4)
                                layer.Pixels[j]=(byte)(layer.Pixels[j]*layer.Opacity/255);
                        }
                        layers.RemoveAll(x=>x.Pixels.Length==0);Editable=layers.Count>0;
                    }
                }catch(Exception ex) when(ex is IOException || ex is InvalidDataException || ex is OverflowException){
                    layers.Clear();Editable=false;
                }
            }
            reader.BaseStream.Position=end;
            try{
                var lengths=Lengths(U16(),height*channels);
                var pixels=new byte[width*height*4];
                for(int i=0;i<3;i++)Channel(pixels,width,height,2-i,lengths,i*height);
                if(alpha && channels>=4)Channel(pixels,width,height,3,lengths,3*height);
                else for(int i=3;i<pixels.Length;i+=4)pixels[i]=255;
                merged=pixels;
            }catch(Exception ex) when(ex is IOException || ex is InvalidDataException){
                if(!Editable)throw Invalid();
            }
        }
        Layer Record(){
            var l=new Layer{Y=I32(),X=I32()};
            l.H=checked(I32()-l.Y);l.W=checked(I32()-l.X);
            int count=U16();
            if(count>56 || l.W<0 || l.H<0 || l.W>16384 || l.H>16384)throw Invalid();
            for(int i=0;i<count;i++)l.Channels.Add((I16(),Len(true)));
            if(Code()!="8BIM" || Code()!="norm")throw Invalid();
            l.Opacity=input.ReadByte();
            if(input.ReadByte()!=0)throw Invalid();
            l.Visible=(input.ReadByte()&2)==0;Skip(1);
            long end=End(Len());
            if(Len()!=0)throw Invalid(); // masks, clipping and non-normal blends use the merged view
            Skip(Len());
            int n=input.ReadByte();
            l.Name=Encoding.Default.GetString(input.ReadBytes(n));
            Skip((4-((n+1)%4))%4);
            while(Pos+12<=end){
                var sig=Code();var key=Code();
                if(sig!="8BIM" && sig!="8B64")throw Invalid();
                int bytes=Len(sig=="8B64");
                var next=End(bytes);
                if(next>end)throw Invalid();
                if(key=="luni"){
                    int chars=Len();
                    if(chars>0 && chars<=1024 && chars*2<=bytes-4)
                        l.Name=Encoding.BigEndianUnicode.GetString(input.ReadBytes(chars*2)).TrimEnd('\0');
                }
                input.BaseStream.Position=next;
            }
            if(Pos>end)throw Invalid();
            input.BaseStream.Position=end;
            if(string.IsNullOrWhiteSpace(l.Name))l.Name="图层 "+(layers.Count+1);
            return l;
        }
        int[]? Lengths(int compression,int rows){
            if(compression==0)return null;
            if(compression!=1)throw Invalid();
            var lengths=new int[rows];
            for(int i=0;i<rows;i++)lengths[i]=large?Len():U16();
            return lengths;
        }
        void Channel(byte[] pixels,int w,int h,int component,int[]? lengths,int offset){
            var row=new byte[w];
            for(int y=0;y<h;y++){
                if(lengths==null){
                    if(input.Read(row,0,w)!=w)throw Invalid();
                }else{
                    int n=lengths[offset+y];
                    if(n>w*3+32)throw Invalid();
                    long end=End(n);int x=0;
                    while(Pos<end && x<w){
                        int op=input.ReadSByte();
                        if(op==-128)continue;
                        int len=Math.Abs(op)+1;
                        if(x+len>w)throw Invalid();
                        if(op<0){
                            var value=input.ReadByte();
                            for(int j=0;j<len;j++)row[x+j]=value;
                        }else if(input.Read(row,x,len)!=len)throw Invalid();
                        x+=len;
                    }
                    if(x!=w || Pos>end)throw Invalid();
                    input.BaseStream.Position=end;
                }
                for(int x=0,j=(y*w*4)+component;x<w;x++,j+=4)pixels[j]=row[x];
            }
        }
        static Bitmap ImageOf(byte[] pixels,int w,int h){
            var image=new Bitmap(w,h,PixelFormat.Format32bppArgb);
            var bits=image.LockBits(new Rectangle(0,0,w,h),ImageLockMode.WriteOnly,PixelFormat.Format32bppArgb);
            try{Marshal.Copy(pixels,0,bits.Scan0,pixels.Length);}
            finally{image.UnlockBits(bits);}
            return image;
        }
        internal Bitmap Flatten(bool[]? visible){
            if(visible==null && merged!=null)return ImageOf(merged,width,height);
            if(!Editable || visible==null || layers.Count!=visible.Length)throw Invalid();
            var image=new Bitmap(width,height,PixelFormat.Format32bppArgb);
            using var g=Graphics.FromImage(image);
            for(int i=0;i<layers.Count;i++){
                if(!visible[i])continue;
                var l=layers[i];
                using var bitmap=ImageOf(l.Pixels,l.W,l.H);
                g.DrawImageUnscaled(bitmap,l.X,l.Y);
            }
            return image;
        }
    }
}
