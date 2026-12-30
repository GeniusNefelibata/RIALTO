using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;

namespace Rialto {
    internal static class UhdArt {
        internal static event Action<string> Ready;
        internal static void Notify(string id) { var changed=Ready; if(changed!=null)changed(id); }
        internal static bool Enabled(AppStore store) {
            return store.Config.AutoMatch && store.GetPrefStr("autoUhdArt","yes")!="no";
        }
        internal static string PathFor(AppStore store,string key) {
            return Path.Combine(store.DataDir,"cinema4k",key+".jpg");
        }

        static bool EligibleUhd(int w,int h) {
            return w>=3840 && h>=2160 && (long)w*h<=34000000 &&
                   w>=1.6*h && w<=2.45*h;
        }
        static bool Eligible(int w,int h) {
            return w>=1920 && h>=1080 && (long)w*h<=34000000 &&
                   w>=1.55*h && w<=2.45*h;
        }
        // Prefer 4K textless backdrops first; fall back cleanly to 1080p/2K textless backdrops when no 4K exists.
        internal static IEnumerable<string> Candidates(string html) {
            var matches=Regex.Matches(html,@"data-image-url=""(https://image\.tmdb\.org/t/p/original/\w+\.jpg)"" data-image-width=""(\d{1,5})"" data-image-height=""(\d{1,5})"" data-language=""xx-XX""",RegexOptions.None,TimeSpan.FromSeconds(2));
            return matches.Cast<Match>()
                .Select(m=>new{Url=m.Groups[1].Value,W=int.Parse(m.Groups[2].Value),H=int.Parse(m.Groups[3].Value)})
                .Where(x=>Eligible(x.W,x.H))
                .OrderByDescending(x=>EligibleUhd(x.W,x.H))
                .ThenBy(x=>EligibleUhd(x.W,x.H)?Math.Abs(x.W/(double)x.H-16.0/9):0.0)
                .ThenByDescending(x=>x.W)
                .ThenBy(x=>Math.Abs(x.W/(double)x.H-16.0/9))
                .Select(x=>x.Url).Distinct().Take(6);
        }
        internal static bool Valid(byte[] bytes) {
            if(bytes.Length<4 || bytes[0]!=255 || bytes[1]!=216 ||
               bytes[bytes.Length-2]!=255 || bytes[bytes.Length-1]!=217)return false;
            try {
                using(var stream=new MemoryStream(bytes)) {
                    var frame=new JpegBitmapDecoder(stream,BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.OnDemand).Frames[0];
                    if(!Eligible(frame.PixelWidth,frame.PixelHeight))return false;
                    // Decode every row before publishing. Only one strip is kept at a time.
                    int stride=(frame.PixelWidth*frame.Format.BitsPerPixel+7)/8;
                    var buffer=new byte[stride*64];
                    for(int y=0;y<frame.PixelHeight;y+=64)
                        frame.CopyPixels(new System.Windows.Int32Rect(0,y,frame.PixelWidth,Math.Min(64,frame.PixelHeight-y)),buffer,stride,0);
                    return true;
                }
            }catch(Exception){return false;}
        }
        internal static async Task<bool> Download(HttpClient http,AppStore db,string path,string resource) {
            var html=await http.GetStringAsync(resource+"/images/backdrops");
            foreach(string url in Candidates(html)){
                if(!Enabled(db)||File.Exists(path))return false;
                byte[] bytes;
                try{bytes=await http.GetByteArrayAsync(url);}catch(HttpRequestException){continue;}
                if(!Valid(bytes))continue;
                if(!Enabled(db))return false;
                return Wordmarks.Publish(path,bytes);
            }
            return false;
        }
    }
}
