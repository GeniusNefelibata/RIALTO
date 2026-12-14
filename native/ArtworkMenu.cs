using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Input;

namespace Rialto
{
    internal static class ArtworkMenu
    {
        internal static Popup Build(Button anchor,AppStore db,MediaItem item,bool canHide,Action refresh,Action reselect)
        {
            var panel=new StackPanel{Margin=new Thickness(7),Width=184};
            var popup=new Popup{PlacementTarget=anchor,Placement=PlacementMode.Bottom,StaysOpen=false,
                VerticalOffset=5,AllowsTransparency=true,PopupAnimation=Liquid.Motion?PopupAnimation.Fade:PopupAnimation.None,
                Child=new Border{Background=Liquid.Panel,CornerRadius=new CornerRadius(17),BorderThickness=new Thickness(1),
                    BorderBrush=Liquid.Rim,Child=panel}};
            var caption=Liquid.Text("首页主图",12,CinemaTheme.MutedBrush,FontWeights.Normal);
            caption.Margin=new Thickness(12,5,0,7);panel.Children.Add(caption);
            string current=StudioArt.Choice(db,item);
            Action<string,string> add=delegate(string key,string label){
                bool selected=key=="file"?current.StartsWith("custom_",StringComparison.Ordinal):current==key || current.EndsWith("|"+key,StringComparison.Ordinal);
                var content=new Grid();
                content.Children.Add(Liquid.Text(label,13,selected?CinemaTheme.Accent2Brush:CinemaTheme.TextBrush,FontWeights.Medium));
                if(selected){
                    var mark=CinemaTheme.MakeIcon("check",15,CinemaTheme.AccentBrush);
                    mark.HorizontalAlignment=HorizontalAlignment.Right;content.Children.Add(mark);
                }
                Brush normal=selected?(Brush)CinemaTheme.AccentSoftBrush:Brushes.Transparent;
                var b=new Button{Content=content,Padding=new Thickness(12,0,12,0),Height=34,HorizontalContentAlignment=HorizontalAlignment.Stretch,
                    Template=CinemaTheme.RoundedButtonTemplate(10),Background=normal,Cursor=Cursors.Hand,BorderThickness=new Thickness(0)};
                b.MouseEnter+=delegate{b.Background=Liquid.Light;};
                b.MouseLeave+=delegate{b.Background=normal;};
                b.Click+=delegate{
                    popup.IsOpen=false;
                    if(key=="hide"){StudioArt.Hide(db,item);reselect();return;}
                    if(key=="restore"){StudioArt.Restore(db);reselect();return;}
                    if(key=="online"){Wordmarks.Gallery(Window.GetWindow(anchor),db,item,false,delegate(string f){StudioArt.Select(db,item,f);refresh();});return;}
                    if(key=="file"){
                        var dlg=new Microsoft.Win32.OpenFileDialog{Title="选择横版主图",Filter="横版图片|*.jpg;*.jpeg;*.png;*.bmp"};
                        var owner=Window.GetWindow(anchor);
                        if(dlg.ShowDialog(owner)!=true)return;
                        try{StudioArt.Import(db,item,dlg.FileName);}
                        catch(Exception e){MessageBox.Show(owner,e.Message,"主图未更换",MessageBoxButton.OK,MessageBoxImage.Warning);return;}
                    }else StudioArt.Select(db,item,key);
                    refresh();
                };
                panel.Children.Add(b);
            };
            add("auto","自动选图与取景");
            if(StudioArt.Still(db,item,db.ResolveBackdropLocalPath(item))!=null){
                add("top","保留上方");add("middle","居中取景");add("bottom","保留下方");
            }
            panel.Children.Add(new Border{Height=1,Margin=new Thickness(10,5,10,5),Background=CinemaTheme.LineStrongBrush});
            add("online","在线选择 4K 剧照…");add("file","选择本地横图…");
            if(canHide)add("hide","隐藏当前主图");
            if(StudioArt.HasHidden(db))add("restore","恢复已隐藏的主图");
            popup.PreviewKeyDown+=delegate(object s,KeyEventArgs e){if(e.Key==Key.Escape){popup.IsOpen=false;anchor.Focus();e.Handled=true;}};
            popup.Opened+=delegate{((Button)panel.Children[1]).Focus();};
            anchor.Unloaded+=delegate{popup.IsOpen=false;};
            return popup;
        }
    }
}
