using System.Windows;
using System.Windows.Controls;

namespace Ekrano_valdymas;
internal static class HeaderSelectionStyle
{
    internal static Style Create(bool fillContent=false,bool darkSelection=false)
    {
        var style=new Style(typeof(Button),(Style)Application.Current.FindResource("ModuleOptionsButtonStyle"));
        style.Setters.Add(new Setter(Control.TemplateProperty,(ControlTemplate)System.Windows.Markup.XamlReader.Parse($$"""
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="Button">
          <Border x:Name="surface" CornerRadius="7" Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="{TemplateBinding BorderThickness}">
            <ContentPresenter HorizontalAlignment="{TemplateBinding HorizontalContentAlignment}" VerticalAlignment="{{(darkSelection?"Stretch":"Center")}}"/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="surface" Property="Background" Value="#28FFFFFF"/></Trigger>
            <Trigger Property="Selector.IsSelected" Value="True"><Setter TargetName="surface" Property="Background" Value="{{(darkSelection?"#DB181818":"#48FFFFFF")}}"/></Trigger>
            <Trigger Property="IsPressed" Value="True"><Setter TargetName="surface" Property="Background" Value="{{(darkSelection?"#EB292929":"#60FFFFFF")}}"/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
        """)));
        style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty,fillContent?HorizontalAlignment.Stretch:HorizontalAlignment.Center));
        return style;
    }
}
