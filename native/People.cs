using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Rialto {
 internal static partial class Wordmarks {
    // Alternate full names verified against the same title’s cast. No partial matches.
    static readonly Dictionary<string,string> aliases=new Dictionary<string,string>{
        {"基里安墨菲","基利安墨菲"},
        {"爱德华哈里森诺顿","爱德华诺顿"},
        {"乔什奥康纳","乔希奥康纳"},
        {"詹姆斯伯罗斯","jamesburrows"},
        {"欧文哈里斯","owenharris"},
        {"菲尔罗德","菲尔洛德"},
        {"tedwass","泰德沃斯"},
        {"詹姆斯瓦特金斯","詹姆斯沃特金斯"},
        {"戴姆森伊德瑞斯","达姆森伊卓瑞斯"},
        {"蒂莫西范帕腾","蒂莫西范帕顿"},
        {"布莱恩柯克","布莱恩寇克"},
        {"阿兰泰勒","艾伦泰勒"},
        {"艾米丽芭尔多尼","艾米丽巴尔多尼"},
        {"莫瑞史特林","莫利斯特林"},
        {"尼古拉斯达格斯","尼古拉斯达戈斯托"},
        {"本温斯顿","benwinston"},
        {"麦尔斯费舍","迈尔斯费舍尔"},
        {"大卫努特尔","davidnutter"},
        {"盖伊诺曼比","guynormanbee"},
        {"约翰贝林","johnbehring"},
        {"亚当b斯坦","亚当b斯坦因"},
        {"鲁伯特山德斯","鲁伯特桑德斯"},
        {"乔汉菲利普阿斯巴克","皮鲁埃斯贝克"},
        {"鲍比坎波","罗伯特坎波塞科"},
        {"尼克扎诺","尼克赞诺"},
        {"赞达亚","赞达亚科尔曼"}
    };
    static string NameKey(string s){var key=Regex.Replace(WebUtility.HtmlDecode(s),@"[\s·•.・]","").ToLowerInvariant();string alias;return aliases.TryGetValue(key,out alias)?alias:key;}
    internal static Dictionary<string,string> Photos(string html){
        var map=new Dictionary<string,string>();
        foreach(Match match in Regex.Matches(html,@"<img [^>]{0,2000}?(https://media\.themoviedb\.org/t/p/w132_and_h132_face/\w+\.jpg)[^>]{0,300}?alt=""([^""]+)""",RegexOptions.None,TimeSpan.FromSeconds(2))){
            var key=NameKey(match.Groups[2].Value);var url=match.Groups[1].Value;
            if(map.ContainsKey(key)&&map[key]!=url)map[key]="";else map[key]=url;
        }
        return map;
    }
    // All dictionaries are owned by the WPF dispatcher. Cache lookups do not wait
    // for another title's HTTP request. Sharing tasks also covers hover -> open.
    static readonly SemaphoreSlim pageSlots=new SemaphoreSlim(2);
    static readonly SemaphoreSlim imageSlots=new SemaphoreSlim(5);
    static readonly Dictionary<string,Task<Dictionary<string,string>>> pages=new Dictionary<string,Task<Dictionary<string,string>>>();
    static readonly Dictionary<string,Task<ImageSource>> images=new Dictionary<string,Task<ImageSource>>();
    static readonly Dictionary<string,DateTime> retryAfter=new Dictionary<string,DateTime>();
    static string PortraitPath(AppStore db,MediaItem item,string name){
        return Path.Combine(db.DataDir,"portraits",AppStore.Sha1Short(MainViews.ArtKey(item)+"|"+name,32)+".jpg");
    }
    static List<string> Names(MediaItem item){
        return item.Meta.Directors.Concat(item.Meta.Actors).Where(n=>!string.IsNullOrWhiteSpace(n)).Distinct().ToList();
    }
    static async Task<Dictionary<string,string>> GetPage(AppStore db,MediaItem item,string resource){
        if(resource==null)resource=await Resource(db,item);
        if(resource==null||!db.Config.AutoMatch)return null;
        await pageSlots.WaitAsync();
        try{
            var html=await http.GetStringAsync(resource+"/cast?language=zh-CN");
            return await Task.Run(()=>Photos(html));
        }finally{pageSlots.Release();}
    }
    static async Task<Dictionary<string,string>> Page(AppStore db,MediaItem item,string resource){
        string key=MainViews.ArtKey(item)+"|"+Identity(item);
        Task<Dictionary<string,string>> task;
        if(pages.TryGetValue(key,out task))return await task;
        DateTime until;if(retryAfter.TryGetValue(key,out until)&&until>DateTime.UtcNow)return null;
        pages[key]=task=GetPage(db,item,resource);
        try{
            var result=await task;
            if(result!=null&&result.Count>0){
                if(pages.Count>32)pages.Remove(pages.First(p=>p.Value.IsCompleted).Key);
                return result;
            }
        }catch(Exception e){db.Log("Cast lookup "+e.GetType().Name);}
        pages.Remove(key);retryAfter[key]=DateTime.UtcNow.AddMinutes(2);return null;
    }
    static async Task<ImageSource> FetchPhoto(AppStore db,string path,string url){
        await imageSlots.WaitAsync();
        try{
            if(!db.Config.AutoMatch)return null;
            var data=await http.GetByteArrayAsync(url);
            return await Task.Run(()=>{
                var bitmap=Decode(data,132);
                Publish(path,data);
                return (ImageSource)bitmap;
            });
        }finally{imageSlots.Release();}
    }
    static async Task ShowPhoto(AppStore db,string path,string url,Border face){
        Task<ImageSource> task;
        ImageSource image=ImageCache.LoadLocal(path,132);
        if(image==null){
            DateTime until;if(retryAfter.TryGetValue(path,out until)&&until>DateTime.UtcNow)return;
            if(!images.TryGetValue(path,out task))images[path]=task=FetchPhoto(db,path,url);
            try{image=await task;}
            catch{retryAfter[path]=DateTime.UtcNow.AddSeconds(30);db.Log("Portrait unavailable");}
            finally{images.Remove(path);}
        }
        if(image!=null&&face!=null&&face.IsLoaded){
            face.Child=null;face.Background=new ImageBrush(image){Stretch=Stretch.UniformToFill};
        }
    }
    static async Task Portraits(AppStore db,MediaItem item,Dictionary<string,Border> targets,string resource=null){
        if(!db.Config.AutoMatch||targets.Count==0)return;
        try{
            var photos=await Page(db,item,resource);
            if(photos==null)return;
            var work=new List<Task>();
            foreach(var pair in targets){
                string url;
                if(!photos.TryGetValue(NameKey(pair.Key),out url)||string.IsNullOrEmpty(url))continue;
                work.Add(ShowPhoto(db,PortraitPath(db,item,pair.Key),url,pair.Value));
            }
            await Task.WhenAll(work);
        }catch(Exception e){db.Log("Portrait lookup "+e.GetType().Name);}
    }
    internal static async void WarmPeople(AppStore db,MediaItem item,FrameworkElement hover=null,string resource=null){
        if(item.Meta==null||!db.Config.AutoMatch)return;
        if(hover!=null){
            await Task.Delay(300);
            if(!hover.IsLoaded||!hover.IsMouseOver)return;
        }
        var missing=Names(item).Take(4).Where(n=>!File.Exists(PortraitPath(db,item,n))).ToDictionary(n=>n,n=>(Border)null);
        await Portraits(db,item,missing,resource);
    }

    internal static void People(StackPanel panel,AppStore db,MediaItem item,Action<MediaItem> open,DockPanel header,BrowseMemory memory){
        var m=item.Meta;var names=m.Directors.Concat(m.Actors).Where(n=>!string.IsNullOrWhiteSpace(n)).Distinct().ToList();
        if(names.Count==0)return;
        var grid=new System.Windows.Controls.Primitives.UniformGrid{Columns=4};
        var targets=new Dictionary<string,Border>();
        foreach(var person in names){
            var name=person;
            var cell=new StackPanel{Margin=new Thickness(2,1,2,12)};
            var file=PortraitPath(db,item,name);
            var face=new Border{Width=62,Height=62,CornerRadius=new CornerRadius(31),Background=Liquid.Glass,Tag=file,
                BorderThickness=new Thickness(1),BorderBrush=Liquid.Rim,RenderTransformOrigin=new Point(.5,.5)};
            var image=ImageCache.LoadLocal(file,132);
            if(image==null){
                Silhouette(face);targets[name]=face;
            }else face.Background=new ImageBrush(image){Stretch=Stretch.UniformToFill};
            cell.Children.Add(face);
            var label=Liquid.Text(name,12,Brushes.White,FontWeights.Medium);
            label.TextAlignment=TextAlignment.Center;label.TextTrimming=TextTrimming.CharacterEllipsis;label.Margin=new Thickness(0,7,0,4);
            cell.Children.Add(label);
            var role=Liquid.Text(m.Directors.Contains(name)?"导演":"主演",11,CinemaTheme.MutedBrush,FontWeights.Normal);
            role.HorizontalAlignment=HorizontalAlignment.Center;cell.Children.Add(role);
            var b=new Button{Content=cell,ToolTip=name+" · 查看片库作品",HorizontalContentAlignment=HorizontalAlignment.Stretch,
                Background=Brushes.Transparent,BorderThickness=new Thickness(0),Cursor=System.Windows.Input.Cursors.Hand,Template=CinemaTheme.RoundedButtonTemplate(12)};
            var zoom=new ScaleTransform();face.RenderTransform=zoom;
            Action<double> scale=x=>{zoom.BeginAnimation(ScaleTransform.ScaleXProperty,Liquid.To(x,190));zoom.BeginAnimation(ScaleTransform.ScaleYProperty,Liquid.To(x,190));};
            Action paint=delegate{
                bool hot=b.IsMouseOver || b.IsKeyboardFocusWithin;
                face.BorderBrush=hot?CinemaTheme.AccentBrush:Liquid.Rim;
                label.Foreground=hot?CinemaTheme.Accent2Brush:Brushes.White;
                if(Liquid.Motion)scale(hot?1.045:1);
            };
            b.MouseEnter+=delegate{paint();};b.MouseLeave+=delegate{paint();};b.IsKeyboardFocusWithinChanged+=delegate{paint();};
            b.Uid="actor:"+name;
            b.Click+=delegate{ShowFilms(b,db,item,name,open);};
            if(!memory.Cast && grid.Children.Count>=4)b.Visibility=Visibility.Collapsed;
            grid.Children.Add(b);
        }
        panel.Children.Add(grid);
        Action load=async delegate{await Portraits(db,item,targets.Where(p=>p.Value.IsVisible&&p.Value.Child!=null).ToDictionary(p=>p.Key,p=>p.Value));};
        if(names.Count>4){
            var toggle=CinemaTheme.CreateGlassButton("全部 "+names.Count+" 位",null,30,12);toggle.HorizontalAlignment=HorizontalAlignment.Left;
            bool expanded=memory.Cast;if(expanded)CinemaTheme.SetButtonText(toggle,"收起");toggle.Click+=delegate{expanded=memory.Cast=!expanded;CinemaTheme.SetButtonText(toggle,expanded?"收起":"全部 "+names.Count+" 位");
                foreach(UIElement child in grid.Children.Cast<UIElement>().Skip(4))child.Visibility=expanded?Visibility.Visible:Visibility.Collapsed;if(expanded)load();};
            DockPanel.SetDock(toggle,Dock.Right);header.Children.Insert(0,toggle);
        }
        grid.Loaded+=delegate{load();};
    }
 }
}
