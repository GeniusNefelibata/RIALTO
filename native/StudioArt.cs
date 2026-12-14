using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Security.Cryptography;

namespace Rialto
{
    // Keep the library's scraped still and poster intact. Choices belong to this edition.
    internal static class StudioArt
    {
        static string Key(MediaItem item) { return "studioArt_"+AppStore.Sha1Short(item.Id,24); }
        const string HiddenKey="studioHidden";
        internal static bool HasHidden(AppStore db) {return db.GetPrefStr(HiddenKey,"").Length>0;}
        internal static bool Hidden(AppStore db,MediaItem item)
        {
            return db.GetPrefStr(HiddenKey,"").Contains(Key(item)+";");
        }
        internal static void Hide(AppStore db,MediaItem item)
        {
            if(!Hidden(db,item))db.SavePref(HiddenKey,db.GetPrefStr(HiddenKey,"")+Key(item)+";");
        }
        internal static void Restore(AppStore db){db.SavePref(HiddenKey,"");}
        internal static string Choice(AppStore db,MediaItem item) { return db.GetPrefStr(Key(item),"auto"); }
        internal static void Select(AppStore db,MediaItem item,string value)
        {
            string file=Choice(db,item).Split('|')[0];
            if((value=="top" || value=="middle" || value=="bottom") && file.StartsWith("custom_",StringComparison.Ordinal))
                value=file+"|"+value;
            db.SavePref(Key(item),value);
            if(value=="auto"||value.StartsWith("custom_"))db.SavePref("detail4k_"+MainViews.ArtKey(item),value.Split('|')[0]);
        }

        // The user rejected this particular still. A replacement with the same
        // movie ID or filename must be eligible without any intervention.
        static bool Rejected(string file)
        {
            if(string.IsNullOrEmpty(file))return false;
            try{
                if(new FileInfo(file).Length!=182601)return false;
                using(var stream=File.OpenRead(file))
                using(var hash=SHA256.Create())
                    return BitConverter.ToString(hash.ComputeHash(stream)).Replace("-","")==
                        "97CCA8BB0A9D1B4D9A6D264E36ECD608A0CC0B09FB18A457BB4C10BD2AF084D8";
            }catch{return false;}
        }
        internal static string Still(AppStore db,MediaItem item,string path)
        {
            string pick=Choice(db,item);
            if(pick.StartsWith("custom_",StringComparison.Ordinal)){
                string local=Path.Combine(db.CoverDir,Path.GetFileName(pick.Split('|')[0]));
                if(File.Exists(local)&&Panorama.Clarity(local)==5)return local;
            }
            var uhd=UhdArt.PathFor(db,MainViews.ArtKey(item));
            if(File.Exists(uhd))return uhd;
            return Rejected(path)?null:path;
        }
        internal static void Import(AppStore db,MediaItem item,string filename)
        {
            if(new FileInfo(filename).Length>32*1024*1024)throw new IOException("请选择不超过 32 MB 的图片。");
            var test=ImageCache.LoadLocal(filename,240);
            if(test==null || Panorama.Clarity(filename)!=5)
                throw new IOException("请选择至少 3840 × 2160 的横图。");
            string saved=db.SaveCustomCover("studio_"+AppStore.Sha1Short(item.Id),filename);
            Select(db,item,Path.GetFileName(saved));
        }
        // Locate horizontal bands of detail. A bright, empty sky should not take
        // half the frame. This is a visual-weight heuristic, not face recognition.
        internal static double Focus(BitmapSource src,string choice)
        {
            if(choice.Contains("|"))choice=choice.Split('|')[1];
            if(choice=="top")return 0;
            if(choice=="middle")return .5;
            if(choice=="bottom")return 1;
            if(src==null)return .5;
            try{
                const int w=56,h=42;
                var v=new DrawingVisual();
                using(var dc=v.RenderOpen())dc.DrawImage(src,new Rect(0,0,w,h));
                var mini=new RenderTargetBitmap(w,h,96,96,PixelFormats.Pbgra32);
                mini.Render(v);
                var p=new byte[w*h*4];
                mini.CopyPixels(p,w*4,0);
                double total=0,moment=0;
                for(int y=1;y<h-1;y++){
                    double row=0;
                    for(int x=2;x<w-2;x++){
                        int k=4*(y*w+x)+1;
                        double edge=Math.Abs(p[k+4]-p[k-4])+Math.Abs(p[k+4*w]-p[k-4*w]);
                        row+=Math.Min(72,edge);
                    }
                    double t=(y+.5)/h, weight=row*(1-.8*Math.Abs(.5-t));
                    total+=weight;moment+=t*weight;
                }
                if(total<1)return .5;
                return Math.Max(.32,Math.Min(.68,moment/total+.01));
            }catch{return .5;}
        }
        internal static Rect Frame(double aspect,double box,double focus)
        {
            double w=Math.Min(1,box/aspect),h=Math.Min(1,aspect/box);
            if((focus==0 || focus==1) && h>.92){w*=.92/h;h=.92;}
            return new Rect((1-w)*.50,Math.Max(0,Math.Min(1-h,focus-.5*h)),w,h);
        }
        internal static ImageBrush Crop(BitmapSource source,double box,double focus)
        {
            return new ImageBrush(source){ViewboxUnits=BrushMappingMode.RelativeToBoundingBox,
                Viewbox=Frame(source.PixelWidth/(double)source.PixelHeight,box,focus),Stretch=Stretch.Fill};
        }
    }
}
