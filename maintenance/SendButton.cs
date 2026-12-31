using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;

namespace JustCode;

// Send and stop as drawn icons. The content stays "↑" or "■", which decides the icon.
internal static class SendButton
{
    private const string Names = "xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"";
    private static readonly ControlTemplate face = (ControlTemplate)XamlReader.Parse($$"""
        <ControlTemplate TargetType="Button" {{Names}}>
          <Grid>
            <Ellipse x:Name="Ring" Margin="-3" Stroke="{DynamicResource C8FBBFF}" StrokeThickness="1.5" Visibility="Collapsed"/>
            <Ellipse x:Name="Face" Fill="{TemplateBinding Background}"/>
            <Ellipse x:Name="Light" Fill="White" Opacity="0"/>
            <ContentPresenter x:Name="Icon" HorizontalAlignment="Center" VerticalAlignment="Center"/>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Light" Property="Opacity" Value=".14"/></Trigger>
            <Trigger Property="IsPressed" Value="True"><Setter TargetName="Light" Property="Opacity" Value=".05"/></Trigger>
            <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="Ring" Property="Visibility" Value="Visible"/></Trigger>
            <Trigger Property="IsEnabled" Value="False"><Setter TargetName="Face" Property="Opacity" Value=".3"/><Setter TargetName="Icon" Property="Opacity" Value=".55"/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
        """);
    private static readonly DataTemplate icon = (DataTemplate)XamlReader.Parse($$"""
        <DataTemplate {{Names}}>
          <Grid Width="14" Height="14">
            <Path x:Name="Arrow" Data="M7,12.5 V2 M2.2,6.6 L7,1.8 L11.8,6.6" Stroke="{DynamicResource C142238}" StrokeThickness="2" StrokeStartLineCap="Round" StrokeEndLineCap="Round" StrokeLineJoin="Round"/>
            <Rectangle x:Name="Stop" Width="10" Height="10" RadiusX="2.5" RadiusY="2.5" Fill="{DynamicResource CECEEED}" Visibility="Collapsed"/>
          </Grid>
          <DataTemplate.Triggers>
            <DataTrigger Binding="{Binding}" Value="■"><Setter TargetName="Arrow" Property="Visibility" Value="Collapsed"/><Setter TargetName="Stop" Property="Visibility" Value="Visible"/></DataTrigger>
          </DataTemplate.Triggers>
        </DataTemplate>
        """);

    internal static void Dress(Button button)
    {
        button.Template = face;
        button.ContentTemplate = icon;
        button.Width = button.Height = 32;
        button.MinWidth = button.MinHeight = 0;
        button.Padding = new Thickness(0);
        button.Margin = new Thickness(10, 0, 3, 1);
        button.VerticalAlignment = VerticalAlignment.Center;
        Show(button, false);
    }

    internal static void Show(Button button, bool stopping)
    {
        button.Content = stopping ? "■" : "↑";
        button.Background = stopping ? Theme.Of(86, 93, 90) : Theme.Of(143, 187, 255);
    }
}
