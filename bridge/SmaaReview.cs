using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Numerics;
using System.Security.Cryptography;

internal static unsafe partial class Program
{
    static byte[] LoadPair(string file, out int width, out int height)
    {
        using var bmp=new Bitmap(file);
        width=bmp.Width;height=bmp.Height;
        if(width<64||width>8192||height<32||height>4096||(width&1)!=0)throw new InvalidDataException();
        var area=bmp.LockBits(new(0,0,width,height),ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
        var bytes=new byte[width*height*4];
        try{ for(int y=0;y<height;y++)Marshal.Copy(area.Scan0+y*area.Stride,bytes,y*width*4,width*4); }
        finally{ bmp.UnlockBits(area); }
        return bytes;
    }
    static void SavePair(string path,byte[] bytes,int w,int h)
    {
        fixed(byte* p=bytes)
        {
            using var bmp=new Bitmap(w,h,w*4,PixelFormat.Format32bppArgb,(nint)p);
            bmp.Save(path,ImageFormat.Png);
        }
    }
    static void ExpectSmaa(bool ok,string what){ if(!ok)throw new InvalidOperationException(what); }
    private static int ReviewSmaa(string file,string output)
    {
        Directory.CreateDirectory(output);
        var fit=new VrFitProfile();
        var menu=new VrSettingsMenu();
        menu.Select(15,ref fit);
        var add=menu.Hit(new Vector2(1076/1140f,534/720f));
        var remove=menu.Hit(new Vector2(830/1140f,534/720f));
        ExpectSmaa(!fit.StereoSmaaEnabled && add==117 && remove==116,"menu hit targets");
        menu.Select(add,ref fit);
        string profile=Path.Combine(output,"pilot-settings.json");
        fit.Save(profile);
        ExpectSmaa(VrFitProfile.Load(profile).StereoSmaaEnabled,"persistence");
        foreach(var language in new[]{VrLanguage.English,VrLanguage.Russian})
        {
            using var art=menu.Draw(fit,0,language,"");
            art.Image.Save(Path.Combine(output,"Menu-"+language+".png"),ImageFormat.Png);
        }
        menu.Select(remove,ref fit);
        ExpectSmaa(!fit.StereoSmaaEnabled,"toggle off");
        Console.WriteLine("PASS Performance hit targets, off/on/save/load/off, English and Russian.");
        var original=LoadPair(file,out var w,out var h);
        Marshal.ThrowExceptionForHR(D3D11CreateDevice(0,1,0,0x20,0,0,7,out var dev,out _,out var ctx));
        try
        {
            TestStereoImage(dev,ctx,original,w,h,output,87);
            var diag=new byte[2*513*357*4];
            for(int y=0;y<357;y++)for(int x=0;x<1026;x++)
            {
                int i=(y*1026+x)*4;
                byte gray=(byte)(x<513 ? x<137+y/3 ? 28:222 : x<657+y/2 ? 195:44);
                diag[i]=diag[i+1]=diag[i+2]=gray;diag[i+3]=(byte)(x+3*y);
            }
            TestStereoImage(dev,ctx,diag,1026,357,null,28);
            try {using var bad=new StereoSmaa(dev,ctx,1025,357,28);return 3;}catch(ArgumentException){}
            try {using var bad=new StereoSmaa(dev,ctx,1026,357,10);return 4;}catch(ArgumentException){}
            Console.WriteLine("PASS unsupported dimensions/formats rejected.");
            return 0;
        }
        finally { Marshal.Release(ctx);Marshal.Release(dev); }
    }
    static nint ReviewTexture(nint device,int width,int height,uint format,uint flags,bool staging=false)
    {
        var create=(delegate* unmanaged<nint,SharedTextureDesc*,nint,out nint,int>)(*(nint**)device)[5];
        var d=new SharedTextureDesc{Width=(uint)width,Height=(uint)height,Format=format,BindFlags=flags,Mips=1,ArraySize=1,Samples=1,Usage=staging?3u:0u,CpuAccess=staging?0x20000u:0u};
        Marshal.ThrowExceptionForHR(create(device,&d,0,out var tex));return tex;
    }
    static void ReviewUpload(nint ctx,nint tex,byte[] bytes,int w)
    {
        var update=(delegate* unmanaged<nint,nint,uint,nint,void*,uint,uint,void>)(*(nint**)ctx)[48];
        fixed(byte* p=bytes)update(ctx,tex,0,0,p,(uint)w*4,0);
    }
    private static void TestStereoImage(nint dev,nint ctx,byte[] data,int w,int h,string output,int format)
    {
        nint input=0, dest=0, read=0;
        try
        {
            input=ReviewTexture(dev,w,h,(uint)format,8);
            dest=ReviewTexture(dev,w,h,format==28?29u:91u,32);
            read=ReviewTexture(dev,w,h,(uint)format,0,true);
            using var aa=new StereoSmaa(dev,ctx,w,h,format);
            var m=*(nint**)ctx;
            void Copy(nint to,nint from)=>((delegate* unmanaged<nint,nint,nint,void>)m[47])(ctx,to,from);
            byte[] Readback()
            {
                Copy(read,dest);
                var pixels=new byte[data.Length];
                SharedMappedTexture mapped;
                Marshal.ThrowExceptionForHR(((delegate* unmanaged<nint,nint,uint,uint,uint,SharedMappedTexture*,int>)m[14])(ctx,read,0,1,0,&mapped));
                try{for(int y=0;y<h;y++)Marshal.Copy(mapped.Data+(int)(y*mapped.RowPitch),pixels,y*w*4,w*4);}
                finally{ ((delegate* unmanaged<nint,nint,uint,void>)m[15])(ctx,read,0); }
                return pixels;
            }
            ReviewUpload(ctx,input,data,w);
            Copy(dest,input);
            ExpectSmaa(data.SequenceEqual(Readback()),"copy pass");
            aa.Render(input,dest,0);
            byte[] filtered=Readback();
            aa.Render(input,dest,100);
            byte[] sharp=Readback();
            int[] changes={0,0};
            long total=0;int added=0;
            for(int i=0;i<data.Length;i+=4)
            {
                ExpectSmaa(data[i+3]==filtered[i+3] && data[i+3]==sharp[i+3],"alpha");
                int diff=0;
                for(int c=0;c<3;c++){diff+=Math.Abs(filtered[i+c]-data[i+c]); if(sharp[i+c]!=filtered[i+c])added++;}
                if(diff>0)changes[(i/4%w)/(w/2)]++;
                total+=diff;
            }
            ExpectSmaa(changes.Min()>0 && added>0,"both eyes changed");
            for(int eye=0;eye<2;eye++)
            {
                byte[] altered=(byte[])data.Clone();
                for(int y=0;y<h;y++)altered.AsSpan(y*w*4+eye*w*2,w*2).Fill(19);
                ReviewUpload(ctx,input,altered,w);
                aa.Render(input,dest,100);
                var next=Readback();
                for(int y=0;y<h;y++)
                {
                    int offset=y*w*4+(1-eye)*w*2;
                    ExpectSmaa(sharp.AsSpan(offset,w*2).SequenceEqual(next.AsSpan(offset,w*2)),"cross-eye leakage");
                    int first=y*w*4+eye*w*2; for(int i=first;i<first+w*2;i++)ExpectSmaa(next[i]==19,"flat field");
                }
            }
            ReviewUpload(ctx,input,data,w);
            aa.Render(input,dest,0);
            ExpectSmaa(filtered.SequenceEqual(Readback()),"stale frame");
            Console.WriteLine($"PASS {w}x{h} format {format}. Changed pixels {changes[0]}/{changes[1]}, mean RGB delta {total/(3.0*w*h):F3}/255. Alpha, independent eyes, uniform fields and repeat passed.");
            if(output==null)return;
            SavePair(Path.Combine(output,"original.png"),data,w,h);
            SavePair(Path.Combine(output,"smaa.png"),filtered,w,h);
            SavePair(Path.Combine(output,"smaa-sharp.png"),sharp,w,h);
            // Original bridge's scene sharpening supports RGBA only. Swap R and B to compare on the same source.
            nint rgba=0,rgbaOut=0,rgbaRead=0;
            try
            {
                rgba=ReviewTexture(dev,w,h,28,8);rgbaOut=ReviewTexture(dev,w,h,29,32);rgbaRead=ReviewTexture(dev,w,h,28,0,true);
                var converted=(byte[])data.Clone(); SwapRedBlue(converted);ReviewUpload(ctx,rgba,converted,w);
                using var old=new SceneSharpening(dev,ctx,rgba,(uint)w,(uint)h);
                using var smaaRgb=new StereoSmaa(dev,ctx,w,h,28);
                (dest,rgbaOut)=(rgbaOut,dest);(read,rgbaRead)=(rgbaRead,read);
                old.CopySharpened(dest);var baseline=Readback();SwapRedBlue(baseline);
                SavePair(Path.Combine(output,"current-sharp.png"),baseline,w,h);
                smaaRgb.Render(rgba,dest,0);var same=Readback();SwapRedBlue(same);
                ExpectSmaa(filtered.SequenceEqual(same),"RGBA/BGRA disagreement");
                Console.WriteLine("PASS RGBA / BGRA identical normalized result.");
                Action[] draw={ ()=>Copy(dest,rgba),()=>old.CopySharpened(dest),()=>smaaRgb.Render(rgba,dest,0),()=>smaaRgb.Render(rgba,dest,100) };
                var timing=draw.Select(_=>new double[5]).ToArray();
                for(int i=0;i<5;i++)for(int k=0;k<draw.Length;k++){
                    int t=(k+i)%draw.Length;timing[t][i]=MeasureSharpening(dev,ctx,draw[t]);
                }
                Console.WriteLine("GPU median ms (5 x 80 per mode), copy, old sharpening, SMAA, SMAA + sharpening: "+string.Join(", ",timing.Select(t=>Median(t).ToString("F4"))));
            }
            finally{foreach(var v in new[]{rgba,rgbaOut,rgbaRead})if(v!=0)Marshal.Release(v);}
        }
        finally{foreach(var v in new[]{input,dest,read})if(v!=0)Marshal.Release(v);}
    }
    static void SwapRedBlue(byte[] b){for(int i=0;i<b.Length;i+=4)(b[i],b[i+2])=(b[i+2],b[i]);}
}
