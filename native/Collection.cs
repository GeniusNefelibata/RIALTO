using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Threading;

namespace Rialto {
 public partial class MainWindow {
    internal void CollectionChanged(){if(_prevRoute=="home")ForgetShelf();}
 }
 internal static partial class Wordmarks {
    internal static event Action<string,string,Button> ListChanged;
    internal static bool Listed(AppStore db,MediaItem item,string list){
        return db.GetPrefStr(list+"_"+AppStore.Sha1Short(item.Id,24),"")=="1";
    }
    internal static Button ListButton(AppStore db,MediaItem item,string list){
        bool watch=list=="watch";
        var b=CinemaTheme.CreateGlassButton(watch?"＋":"♡",null,46,19);
        b.Margin=new Thickness(12,0,0,0);b.Width=46;b.Padding=new Thickness(0);b.FontSize=21;b.FontFamily=new FontFamily("Segoe UI Symbol");
        Action paint=delegate{
            bool yes=Listed(db,item,list);
            string label=watch?(yes?"移出待看":"加入待看"):(yes?"取消收藏":"收藏");
            b.Content=watch?(yes?"✓":"＋"):(yes?"♥":"♡");
            b.Foreground=yes?CinemaTheme.AccentBrush:Brushes.White;
            b.ToolTip=label;
            System.Windows.Automation.AutomationProperties.SetName(b,label);
        };
        paint();
        Action<string,string,Button> sync=(id,kind,source)=>{if(id==item.Id&&kind==list)paint();};
        b.Loaded+=delegate{paint();ListChanged+=sync;};b.Unloaded+=delegate{ListChanged-=sync;};
        b.Click+=delegate{
            db.SavePref(list+"_"+AppStore.Sha1Short(item.Id,24),Listed(db,item,list)?"0":"1");
            paint();
            var w=Window.GetWindow(b) as MainWindow;if(w!=null)w.CollectionChanged();
            var changed=ListChanged;if(changed!=null)changed(item.Id,list,b);
        };
        return b;
    }
    static Window Sheet(Window owner,string title,StackPanel body){
        var w=new Window{Owner=owner,Title=title,Width=754,Height=528,MaxWidth=SystemParameters.WorkArea.Width,
            MaxHeight=SystemParameters.WorkArea.Height,Background=Liquid.Base,Foreground=Brushes.White,
            WindowStartupLocation=WindowStartupLocation.CenterOwner,ShowInTaskbar=false};
        w.FontFamily=CinemaTheme.UiFont;
        w.SourceInitialized+=delegate{CinemaTheme.ApplyDarkTitleBar(w);};
        body.Margin=new Thickness(24);
        body.Children.Add(Liquid.Text(title,21,Brushes.White,FontWeights.SemiBold));
        var sc=new ScrollViewer{Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        Liquid.ScrollStyle(sc);w.Content=sc;
        w.PreviewKeyDown+=delegate(object s,KeyEventArgs e){if(e.Key==Key.Escape)w.Close();};
        return w;
    }
    static bool Custom(AppStore db,string name){
        return name.StartsWith("custom_")&&File.Exists(Path.Combine(db.CoverDir,Path.GetFileName(name)));
    }
    static bool HasLogo(AppStore db,MediaItem i){
        var id=MainViews.ArtKey(i);var mode=db.GetPrefStr(Pref(id),"");
        return Custom(db,mode)||File.Exists(PathFor(db,id));
    }
    static bool HasArt(AppStore db,MediaItem i){
        var id=MainViews.ArtKey(i);
        return Custom(db,db.GetPrefStr("detail4k_"+id,""))||File.Exists(UhdArt.PathFor(db,id));
    }
    internal static string Summary(AppStore db){
        var all=db.GetLibrarySnapshot();
        return "全库 "+all.Count+" 部    ·    4K 剧照 "+all.Count(i=>HasArt(db,i))+"    ·    英文 Logo "+all.Count(i=>HasLogo(db,i));
    }
    internal static void Manage(Window owner,AppStore db){
        var stack=new StackPanel();var w=Sheet(owner,"素材管理",stack);
        var info=Liquid.Text("",15,CinemaTheme.AccentBrush,FontWeights.Medium);
        info.Margin=new Thickness(0,16,0,18);stack.Children.Add(info);
        var retry=CinemaTheme.CreateGlassButton("补全缺失素材",null,36,13);
        retry.HorizontalAlignment=HorizontalAlignment.Left;stack.Children.Add(retry);
        var rows=new StackPanel{Margin=new Thickness(0,16,0,0)};stack.Children.Add(rows);
        Func<List<MediaItem>> missing=()=>db.GetLibrarySnapshot().Where(i=>!HasArt(db,i)||!HasLogo(db,i)).ToList();
        Action draw=delegate{
            rows.Children.Clear();var left=missing();info.Text=Summary(db)+"    ·    缺少素材 "+left.Count+" 部";
            retry.IsEnabled=left.Count>0&&db.Config.AutoMatch;
            if(!db.Config.AutoMatch)rows.Children.Add(Liquid.Text("自动匹配已关闭，可在设置中开启。",14,Brushes.White,FontWeights.Normal));
            if(left.Count==0)rows.Children.Add(Liquid.Text("剧照与 Logo 均已保存到本地。",14,Brushes.White,FontWeights.Normal));
            foreach(var entry in left){
                var i=entry;var id=MainViews.ArtKey(i);
                var row=new DockPanel{Margin=new Thickness(0,6,0,6)};
                var b=CinemaTheme.CreateGlassButton("重试",null,34,13);
                b.Click+=delegate{Retry(db,i);};DockPanel.SetDock(b,Dock.Right);row.Children.Add(b);
                var label=Liquid.Text(i.DisplayTitle+"    "+(HasArt(db,i)?"":"缺 4K 剧照  ")+(HasLogo(db,i)?"":"缺 Logo  ")+
                    (db.GetPrefStr(Pref(id),"")=="text"?"已选择文字片名  ":"")+Status(id),14,Brushes.White,FontWeights.Normal);
                label.TextWrapping=TextWrapping.Wrap;label.VerticalAlignment=VerticalAlignment.Center;
                row.Children.Add(label);rows.Children.Add(row);
            }
        };
        retry.Click+=delegate{foreach(var i in missing())Retry(db,i);};
        Action<string,string> changed=delegate{draw();};
        draw();StatusChanged+=changed;try{w.ShowDialog();}finally{StatusChanged-=changed;}
    }

    // Use the same serial resolver as automatic matching. Never send local IDs.
    static async Task<string> Resource(AppStore db,MediaItem item){
        var m=item.Meta;if(m==null)return null;
        string kind=item.Kind=="tv"?"tv":"movie";
        int year=m.Year??item.Year??0;
        var titles=Titles(m.OriginalTitle,m.Title,kind);
        if(year<1880||titles.Length==0)return null;
        await gate.WaitAsync();
        try{return await Task.Run(()=>Resolve(db,MainViews.ArtKey(item),kind,titles,year));}
        finally{gate.Release();}
    }
    static BitmapSource Decode(byte[] data,int width){
        using(var s=new MemoryStream(data)){
            var b=new BitmapImage();b.BeginInit();b.CacheOption=BitmapCacheOption.OnLoad;b.DecodePixelWidth=width;
            b.StreamSource=s;b.EndInit();b.Freeze();return b;
        }
    }
    internal static void Gallery(Window owner,AppStore db,MediaItem item,bool logo,Action<string> apply){
        var stack=new StackPanel();var w=Sheet(owner,logo?"选择英文 Logo":"选择 4K 横屏剧照",stack);
        var info=Liquid.Text("正在查找可用素材…",14,CinemaTheme.MutedBrush,FontWeights.Normal);
        info.Margin=new Thickness(0,14,0,14);stack.Children.Add(info);
        var tiles=new WrapPanel();stack.Children.Add(tiles);
        w.Loaded+=async delegate{
            try{
                var resource=await Resource(db,item);
                if(resource==null){info.Text="未能确认影片，请核对片名和年份。";return;}
                if(!w.IsVisible)return;
                var html=await http.GetStringAsync(resource+(logo?"/images/logos?image_language=en":"/images/backdrops"));
                var urls=(logo?Candidates(html):UhdArt.Candidates(html)).Distinct().ToList();
                foreach(var candidate in urls){
                    if(!w.IsVisible)return;
                    var url=candidate;
                    try{
                        var preview=await http.GetByteArrayAsync(url.Replace("/original/","/w500/"));
                        var bitmap=await Task.Run(()=>Decode(preview,480));
                        if(!w.IsVisible)return;
                        var b=new Button{Width=322,Height=178,Margin=new Thickness(0,0,12,12),Cursor=Cursors.Hand,
                            Template=CinemaTheme.RoundedButtonTemplate(14),Background=Liquid.Glass,
                            Content=new Image{Source=bitmap,Stretch=Stretch.Uniform,Width=logo?278:310,Height=logo?130:168}};
                        b.MouseEnter+=delegate{b.Background=Liquid.Light;};b.MouseLeave+=delegate{b.Background=Liquid.Glass;};
                        b.Click+=async delegate{
                            tiles.IsEnabled=false;info.Text="正在下载并校验原图…";
                            try{
                                var data=await http.GetByteArrayAsync(url);
                                if(!await Task.Run(()=>logo?Valid(data,720):UhdArt.Valid(data)))throw new InvalidDataException();
                                if(!w.IsVisible)return;
                                var file="custom_"+(logo?"logo_":"uhd_")+AppStore.Sha1Short(url,24)+(logo?".png":".jpg");
                                Directory.CreateDirectory(db.CoverDir);
                                Publish(Path.Combine(db.CoverDir,file),data);
                                apply(file);w.Close();
                            }catch{info.Text="下载或原图校验失败，原设置已保留，请换一张。";tiles.IsEnabled=true;}
                        };
                        tiles.Children.Add(b);
                        if(tiles.IsEnabled)info.Text="选择后同时用于首页与详情页，原始素材会保留。";
                    }catch{db.Log("Artwork preview unavailable");}
                }
                if(tiles.Children.Count==0)info.Text=urls.Count==0?"暂无符合要求的素材，可从本地导入。":"预览加载失败，请稍后重试。";
            }catch{info.Text="素材服务暂时不可用，请稍后重试。";}
        };
        w.ShowDialog();
    }
 }
}
