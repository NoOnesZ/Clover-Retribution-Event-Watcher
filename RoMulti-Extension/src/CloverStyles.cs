using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;

namespace CloverEventWatcher
{
    // The look of the controls. The templates take every colour from the control itself, so a theme change in RoMulti reaches them.
    internal static class CloverStyles
    {
        private const string Head = "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='";

        // Same blue as the main buttons and switches of RoMulti.
        public static readonly Brush ActionBlue = Frozen(0x25, 0x63, 0xEB);

        public static readonly ControlTemplate Button = Parse("Button'>" +
            "<Grid x:Name='All'><Border CornerRadius='7' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}' Padding='{TemplateBinding Padding}'>" +
            "<ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/></Border>" +
            "<Border x:Name='Shade' CornerRadius='7' Background='{TemplateBinding Foreground}' Opacity='0' IsHitTestVisible='False'/></Grid>" +
            "<ControlTemplate.Triggers>" +
            "<Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Shade' Property='Opacity' Value='0.08'/></Trigger>" +
            "<Trigger Property='IsPressed' Value='True'><Setter TargetName='Shade' Property='Opacity' Value='0.15'/></Trigger>" +
            "<Trigger Property='IsEnabled' Value='False'><Setter TargetName='All' Property='Opacity' Value='0.45'/></Trigger>" +
            "</ControlTemplate.Triggers></ControlTemplate>");

        // The label on the left, the switch on the right.
        public static readonly ControlTemplate Switch = Parse("CheckBox'>" +
            "<DockPanel x:Name='All' Background='Transparent'>" +
            "<Border x:Name='Track' DockPanel.Dock='Right' Width='32' Height='18' CornerRadius='9' Margin='10,0,0,0' VerticalAlignment='Center' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='1'>" +
            "<Ellipse x:Name='Knob' Width='12' Height='12' Margin='2,0' HorizontalAlignment='Left' Fill='{TemplateBinding Foreground}' Opacity='0.6'/></Border>" +
            "<ContentPresenter VerticalAlignment='Center'/></DockPanel>" +
            "<ControlTemplate.Triggers>" +
            "<Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Knob' Property='Opacity' Value='0.85'/></Trigger>" +
            "<Trigger Property='IsChecked' Value='True'><Setter TargetName='Track' Property='Background' Value='#2563EB'/><Setter TargetName='Track' Property='BorderBrush' Value='#2563EB'/>" +
            "<Setter TargetName='Knob' Property='HorizontalAlignment' Value='Right'/><Setter TargetName='Knob' Property='Fill' Value='White'/><Setter TargetName='Knob' Property='Opacity' Value='1'/></Trigger>" +
            "<Trigger Property='IsEnabled' Value='False'><Setter TargetName='All' Property='Opacity' Value='0.45'/></Trigger>" +
            "</ControlTemplate.Triggers></ControlTemplate>");

        // Tag is the grey text while the box is empty.
        public static readonly ControlTemplate TextBox = Parse("TextBox'>" +
            "<Border x:Name='Box' CornerRadius='7' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='1'>" +
            "<Grid><ScrollViewer x:Name='PART_ContentHost' VerticalAlignment='{TemplateBinding VerticalContentAlignment}'/>" +
            "<TextBlock x:Name='Empty' Text='{Binding Tag, RelativeSource={RelativeSource TemplatedParent}}' FontFamily='Segoe UI' Foreground='{TemplateBinding Foreground}' Opacity='0.6' Visibility='Collapsed' IsHitTestVisible='False' TextWrapping='{TemplateBinding TextWrapping}' TextTrimming='CharacterEllipsis' Margin='9,5,9,5' VerticalAlignment='{TemplateBinding VerticalContentAlignment}'/></Grid></Border>" +
            "<ControlTemplate.Triggers>" +
            "<Trigger Property='Text' Value=''><Setter TargetName='Empty' Property='Visibility' Value='Visible'/></Trigger>" +
            "<Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='Box' Property='BorderBrush' Value='#3B82F6'/></Trigger>" +
            "<Trigger Property='IsEnabled' Value='False'><Setter TargetName='Box' Property='Opacity' Value='0.5'/></Trigger>" +
            "</ControlTemplate.Triggers></ControlTemplate>");

        public static readonly ControlTemplate Choice = Parse("RadioButton'>" +
            "<Border CornerRadius='6' Background='{TemplateBinding Background}' Padding='{TemplateBinding Padding}'>" +
            "<ContentPresenter x:Name='Text' HorizontalAlignment='Center' VerticalAlignment='Center' Opacity='0.9'/></Border>" +
            "<ControlTemplate.Triggers><Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Text' Property='Opacity' Value='1'/></Trigger></ControlTemplate.Triggers></ControlTemplate>");

        public static readonly ControlTemplate LogRow = Parse("ListBoxItem'><ContentPresenter Margin='0,2'/></ControlTemplate>");

        public static readonly Geometry Play = Draw("M5,3.2 12.5,8 5,12.8Z");
        public static readonly Geometry Stop = Draw("M4.2,4.2H11.8V11.8H4.2Z");
        public static readonly Geometry Clover = Draw(
            "M8,7.6C6.2,6.2 4.9,5.2 4.9,3.7 4.9,2.5 5.8,1.8 6.6,1.8 7.3,1.8 7.8,2.2 8,2.7 8.2,2.2 8.7,1.8 9.4,1.8 10.2,1.8 11.1,2.5 11.1,3.7 11.1,5.2 9.8,6.2 8,7.6Z " +
            "M8.4,8C9.8,6.2 10.8,4.9 12.3,4.9 13.5,4.9 14.2,5.8 14.2,6.6 14.2,7.3 13.8,7.8 13.3,8 13.8,8.2 14.2,8.7 14.2,9.4 14.2,10.2 13.5,11.1 12.3,11.1 10.8,11.1 9.8,9.8 8.4,8Z " +
            "M8,8.4C9.8,9.8 11.1,10.8 11.1,12.3 11.1,13.5 10.2,14.2 9.4,14.2 8.7,14.2 8.2,13.8 8,13.3 7.8,13.8 7.3,14.2 6.6,14.2 5.8,14.2 4.9,13.5 4.9,12.3 4.9,10.8 6.2,9.8 8,8.4Z " +
            "M7.6,8C6.2,9.8 5.2,11.1 3.7,11.1 2.5,11.1 1.8,10.2 1.8,9.4 1.8,8.7 2.2,8.2 2.7,8 2.2,7.8 1.8,7.3 1.8,6.6 1.8,5.8 2.5,4.9 3.7,4.9 5.2,4.9 6.2,6.2 7.6,8Z");

        public static StackPanel IconAndText(Geometry icon, string text, Brush color)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new Path
            {
                Data = icon,
                Stroke = color,
                StrokeThickness = 1.4,
                StrokeLineJoin = PenLineJoin.Round,
                Width = 16,
                Height = 16,
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
            row.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
            return row;
        }

        // Sealed and frozen parts may be used from every window, whatever thread it runs on.
        private static ControlTemplate Parse(string rest)
        {
            var template = (ControlTemplate)XamlReader.Parse(Head + rest);
            template.Seal();
            return template;
        }

        private static Geometry Draw(string path)
        {
            Geometry geometry = Geometry.Parse(path);
            geometry.Freeze();
            return geometry;
        }

        private static Brush Frozen(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }
    }
}
