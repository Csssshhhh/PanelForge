using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Markup;
using System.Windows.Input;
using System.Windows.Threading;
using System.Collections.Concurrent;
namespace PanelForge;

public static class Ui
{
    public const string Ink = "#192F48", Muted = "#60748A", Teal = "#087C72", Line = "#D9E1EB", Paper = "#F1F4F8", White = "#FFFFFF", Red = "#BE4931";
    static readonly ConcurrentDictionary<string, Brush> colors = new();
    public static Brush B(string hex) => colors.GetOrAdd(hex, s => { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(s)); b.Freeze(); return b; });
    public static Application App()
    {
        var app = new Application();
        app.Resources = (ResourceDictionary)XamlReader.Parse("""
        <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
        <Style TargetType="Button">
        <Setter Property="Padding" Value="12,7"/><Setter Property="Margin" Value="3"/><Setter Property="Cursor" Value="Hand"/>
        <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="Button">
        <Border x:Name="box" CornerRadius="5" Padding="{TemplateBinding Padding}" Background="{TemplateBinding Background}" BorderThickness="1" BorderBrush="{TemplateBinding BorderBrush}">
        <ContentPresenter HorizontalAlignment="{TemplateBinding HorizontalContentAlignment}" VerticalAlignment="Center"/></Border>
        <ControlTemplate.Triggers><Trigger Property="IsMouseOver" Value="True"><Setter TargetName="box" Property="BorderBrush" Value="#169F94"/><Setter TargetName="box" Property="Opacity" Value=".8"/></Trigger>
        <Trigger Property="IsPressed" Value="True"><Setter TargetName="box" Property="Opacity" Value=".55"/></Trigger>
        <Trigger Property="IsEnabled" Value="False"><Setter TargetName="box" Property="Opacity" Value=".46"/></Trigger></ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter>
        </Style>
        <Style TargetType="TextBox"><Setter Property="Padding" Value="7,5"/><Setter Property="BorderBrush" Value="#CED9E5"/><Setter Property="VerticalContentAlignment" Value="Center"/><Setter Property="Margin" Value="3"/></Style>
        <Style TargetType="ComboBox"><Setter Property="Padding" Value="6,5"/><Setter Property="Margin" Value="3"/></Style>
        <Style TargetType="DataGrid"><Setter Property="GridLinesVisibility" Value="Horizontal"/><Setter Property="HorizontalGridLinesBrush" Value="#E7EDF4"/><Setter Property="HeadersVisibility" Value="Column"/><Setter Property="RowHeight" Value="32"/><Setter Property="ColumnHeaderHeight" Value="34"/><Setter Property="AlternatingRowBackground" Value="#F6F9FC"/><Setter Property="BorderBrush" Value="#DCE3EA"/><Setter Property="Background" Value="White"/></Style>
        </ResourceDictionary>
        """);
        app.DispatcherUnhandledException += (_, e) => { Error(e.Exception); e.Handled = true; };
        return app;
    }
    public static void Init(Window w, string title, int width = 1280, int height = 810)
    {
        w.Title = title; w.FontFamily = new("Microsoft YaHei UI"); w.FontSize = 13; w.Background = B(Paper); w.Foreground = B(Ink);
        w.Width = Math.Min(SystemParameters.WorkArea.Width, width); w.Height = Math.Min(SystemParameters.WorkArea.Height, height);
        w.WindowStartupLocation = WindowStartupLocation.CenterScreen;
    }
    public static TextBlock Text(string text, double size = 13, string color = Ink, bool bold = false) => new()
    {
        Text = text,
        Foreground = B(color),
        FontSize = size,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis,
        Margin = new Thickness(4, 3, 4, 3)
    };
    public static Button Btn(string title, Action click, string color = White, string fg = Ink)
    {
        var b = new Button { Content = title, Background = B(color), Foreground = B(fg), BorderBrush = B(color == White ? Line : color), VerticalAlignment = VerticalAlignment.Center };
        b.Click += (_, _) => { try { click(); } catch (Exception e) { Error(e); } }; return b;
    }
    public static Button MainBtn(string title, Action click) => Btn(title, click, Teal, White);
    public static void Error(Exception e) => MessageBox.Show(e.GetBaseException().Message, "PanelForge", MessageBoxButton.OK, MessageBoxImage.Warning);
    public static bool Ask(string message) => MessageBox.Show(message, "PanelForge · 请确认", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
    public static Border Box(UIElement child, string color = White, int padding = 10, int radius = 0) => new() { Child = child, Background = B(color), Padding = new Thickness(padding), CornerRadius = new CornerRadius(radius) };
    public static T Add<T>(this T panel, params UIElement[] items) where T : Panel { foreach (var x in items) panel.Children.Add(x); return panel; }
    public static StackPanel Row(params UIElement[] items) => new StackPanel { Orientation = Orientation.Horizontal }.Add(items);
    public static StackPanel Col(params UIElement[] items) => new StackPanel().Add(items);
    public static ScrollViewer Scroll(UIElement c, bool horizontal = false) => new() { Content = c, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = horizontal ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled };
    public static DockPanel Docked(UIElement center, UIElement? top = null, UIElement? bottom = null, UIElement? left = null, UIElement? right = null)
    {
        var panel = new DockPanel();
        void put(UIElement? c, Dock d) { if (c != null) { DockPanel.SetDock(c, d); panel.Add(c); } }
        put(top, Dock.Top); put(bottom, Dock.Bottom); put(left, Dock.Left); put(right, Dock.Right); return panel.Add(center);
    }
    public static BitmapSource Bitmap(string base64)
    {
        using var stream = new MemoryStream(Convert.FromBase64String(base64)); var image = new BitmapImage();
        image.BeginInit(); image.StreamSource = stream; image.CacheOption = BitmapCacheOption.OnLoad; image.EndInit(); image.Freeze(); return image;
    }
    public static Window Dialog(Window owner, string title, int width, int height)
    {
        var w = new Window { Owner = owner }; Init(w, title, width, height); w.WindowStartupLocation = WindowStartupLocation.CenterOwner; return w;
    }
    public static string? Prompt(Window owner, string title, string old = "")
    {
        var w = Dialog(owner, title, 460, 160); var input = new TextBox { Text = old };
        var ok = MainBtn("确定", () => w.DialogResult = true); ok.IsDefault = true;
        w.Content = Box(Col(input, Row(ok, Btn("取消", w.Close))), White, 16);
        w.Loaded += (_, _) => { input.Focus(); input.SelectAll(); };
        return w.ShowDialog() == true ? input.Text : null;
    }
    public static DispatcherTimer Timer(int ms, Action callback)
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
        timer.Tick += (_, _) => callback(); timer.Start(); return timer;
    }
    public static void Shot(FrameworkElement root, string path)
    {
        root.UpdateLayout();
        var img = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        img.Render(root); var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(img));
        using var output = File.Create(path); encoder.Save(output);
    }
}
