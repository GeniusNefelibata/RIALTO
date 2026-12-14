using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;

namespace Rialto
{
    internal static class Presentation
    {
        internal const string VersionLabel = "RIALTO";

        // Preserve the system tooltip template in high contrast.
        public static void InstallHints()
        {
            var app = Application.Current;
            if (app == null || SystemParameters.HighContrast || app.Resources.Contains(typeof(ToolTip))) return;
            var style = new Style(typeof(ToolTip));
            style.Setters.Add(new Setter(Control.FontFamilyProperty, CinemaTheme.UiFont));
            style.Setters.Add(new Setter(Control.FontSizeProperty, 13.0));
            style.Setters.Add(new Setter(Control.ForegroundProperty, CinemaTheme.TextBrush));
            style.Setters.Add(new Setter(Control.BackgroundProperty, Liquid.Panel));
            style.Setters.Add(new Setter(Control.BorderBrushProperty, Liquid.Rim));
            style.Setters.Add(new Setter(Control.TemplateProperty, (ControlTemplate)XamlReader.Parse(@"
<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='ToolTip'>
  <Border Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}'
          BorderThickness='1' Padding='13,8' CornerRadius='11' MaxWidth='382'>
    <ContentPresenter>
      <ContentPresenter.Resources>
        <Style TargetType='TextBlock'><Setter Property='TextWrapping' Value='Wrap'/></Style>
      </ContentPresenter.Resources>
    </ContentPresenter>
  </Border>
</ControlTemplate>")));
            app.Resources[typeof(ToolTip)] = style;
        }

        private static ControlTemplate toggle;
        internal static CheckBox Preference(string title, string hint, bool enabled, bool first=false)
        {
            var text = new StackPanel { Margin=new Thickness(0,0,20,0) };
            var label = Liquid.Text(title,14,CinemaTheme.TextBrush,FontWeights.SemiBold);
            var note = Liquid.Text(hint,12.5,CinemaTheme.MutedBrush,FontWeights.Normal);
            note.TextWrapping=TextWrapping.Wrap;
            note.Margin=new Thickness(0,4,0,0);
            text.Children.Add(label);
            text.Children.Add(note);
            var box = new CheckBox { Content=text, IsChecked=enabled, Cursor=System.Windows.Input.Cursors.Hand,
                BorderBrush=first ? Brushes.Transparent : CinemaTheme.LineBrush,
                Background=CinemaTheme.AccentBrush, Foreground=CinemaTheme.DarkTextBrush };
            AutomationProperties.SetName(box,title);
            AutomationProperties.SetHelpText(box,hint);
            if (SystemParameters.HighContrast) return box;
            if (toggle==null) toggle=(ControlTemplate)XamlReader.Parse(@"
<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
                 xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='CheckBox'>
  <Border BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='0,1,0,0' Padding='0,12' Background='Transparent'>
    <DockPanel>
      <Border x:Name='track' DockPanel.Dock='Right' VerticalAlignment='Center'
              Width='42' Height='24' Background='#394451' BorderBrush='#60FFFFFF' BorderThickness='1' CornerRadius='12'>
        <Ellipse x:Name='knob' Fill='#E4EBF5' Width='16' Height='16' Margin='3,0' HorizontalAlignment='Left'/>
      </Border>
      <ContentPresenter VerticalAlignment='Center'/>
    </DockPanel>
  </Border>
  <ControlTemplate.Triggers>
    <Trigger Property='IsChecked' Value='True'>
      <Setter TargetName='track' Property='Background' Value='{Binding Background,RelativeSource={RelativeSource TemplatedParent}}'/>
      <Setter TargetName='knob' Property='Fill' Value='{Binding Foreground,RelativeSource={RelativeSource TemplatedParent}}'/>
      <Setter TargetName='knob' Property='HorizontalAlignment' Value='Right'/>
    </Trigger>
    <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='track' Property='BorderBrush' Value='White'/></Trigger>
    <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='track' Property='BorderBrush' Value='White'/></Trigger>
  </ControlTemplate.Triggers>
</ControlTemplate>");
            box.Template=toggle;
            return box;
        }

        internal static FrameworkElement EmptyResults(bool search, bool filtered)
        {
            var stack=new StackPanel { Margin=new Thickness(0,55,0,52) };
            stack.Children.Add(new Border { Width=52, Height=52, CornerRadius=new CornerRadius(26),
                Background=CinemaTheme.AccentSoftBrush, Child=CinemaTheme.MakeIcon(search?"search":"film",23,CinemaTheme.AccentBrush) });
            var title=Liquid.Text(filtered?"没有符合筛选条件的作品":search?"没有找到相关作品":"片库里还没有作品",18,CinemaTheme.TextBrush,FontWeights.SemiBold);
            title.Margin=new Thickness(0,15,0,6);
            
            stack.Children.Add(title);
            stack.Children.Add(Liquid.Text(filtered?"试试重置上方的筛选条件":search?"试试其他片名、演员或导演":"在设置中添加扫描文件夹，然后同步片库",13.5,CinemaTheme.MutedBrush,FontWeights.Normal));
            foreach(FrameworkElement child in stack.Children)child.HorizontalAlignment=HorizontalAlignment.Center;
            return stack;
        }
    }
}
