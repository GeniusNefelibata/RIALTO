using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Rialto
{
    public partial class MainWindow
    {
        Border _navGlass, _navMarker, _brandPill, _floating;
        readonly TranslateTransform _navTx=new TranslateTransform();
        long _scrollStamp;
        string NavRoute { get {return _route=="detail"?_prevRoute:_route;} }
        internal void SetNavImage(BitmapSource frost)
        {
            _navGlass.Background=frost==null?FloatingPillBrush:Liquid.Material(frost,new Rect(.39,.04,.22,.11),206);
        }

        object _shelf;

        FrameworkElement _card, _hiddenPoster;
        int _transition;
        internal void RememberCard(FrameworkElement frame,string id)
        {
            if(Equals(frame.Tag,id))_card=frame;
        }
        Rect BoundsOf(FrameworkElement f)
        {
            if(f==null || !_appLayer.IsAncestorOf(f) || f.ActualWidth<1 || f.ActualHeight<1)return Rect.Empty;
            var r=f.TransformToAncestor(_appLayer).TransformBounds(new Rect(f.RenderSize));
            return r.IntersectsWith(new Rect(_appLayer.RenderSize))?r:Rect.Empty;
        }
        Rect SaveShelf(MediaItem item)
        {
            _shelf=_pageHost.Content;
            
            if(_card!=null && !Equals(_card.Tag,item.Id))_card=null;
            return BoundsOf(_card);
        }
        void ForgetShelf()
        {
            StopFly();
            _shelf=null;_shelfMemory=null;_card=null;
        }
        FrameworkElement DetailPoster(DependencyObject root)
        {
            var b=root as Border;
            if(b!=null && b.Name=="DetailPoster")return b;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++){
                var found=DetailPoster(VisualTreeHelper.GetChild(root,i));
                if(found!=null)return found;
            }
            return null;
        }
        void StopFly()
        {
            ++_transition;
            if(_floating!=null)_appLayer.Children.Remove(_floating);
            if(_hiddenPoster!=null)_hiddenPoster.Opacity=1;
            _floating=null;_hiddenPoster=null;
        }
        void FlyPoster(MediaItem item,Rect from,bool entering)
        {
            if(!Liquid.Motion || item==null || from.IsEmpty || _card==null)return;
            var art=ImageCache.LoadLocal(_store.ResolveCoverLocalPath(item),480);
            if(art==null)return;
            int token=_transition;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(delegate{
                if(token!=_transition || _playerOpen)return;
                FrameworkElement target=entering?DetailPoster(_pageHost):_card;
                var to=BoundsOf(target);
                if(to.IsEmpty || Math.Abs(to.Top-from.Top)>ActualHeight+600)return;
                var scale=new ScaleTransform();
                var move=new TranslateTransform();
                var tx=new TransformGroup();
                tx.Children.Add(scale);tx.Children.Add(move);
                _floating=new Border{Background=new ImageBrush(art){Stretch=Stretch.UniformToFill},
                    Width=to.Width,Height=to.Height,IsHitTestVisible=false,CornerRadius=new CornerRadius(17),
                    VerticalAlignment=VerticalAlignment.Top,HorizontalAlignment=HorizontalAlignment.Left,RenderTransform=tx};
                _hiddenPoster=target;target.Opacity=0;
                _appLayer.Children.Add(_floating);
                double ms=entering?370:330;
                scale.BeginAnimation(ScaleTransform.ScaleXProperty,Liquid.Between(from.Width/to.Width,1,ms));
                scale.BeginAnimation(ScaleTransform.ScaleYProperty,Liquid.Between(from.Height/to.Height,1,ms));
                move.BeginAnimation(TranslateTransform.XProperty,Liquid.Between(from.X,to.X,ms));
                var y=Liquid.Between(from.Y,to.Y,ms);
                y.Completed+=delegate{if(token==_transition)StopFly();};
                move.BeginAnimation(TranslateTransform.YProperty,y);
            }));
        }
    }
}
