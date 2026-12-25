using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Automation;
using System.Windows.Input;
using System.Globalization;
using System.Windows.Media.Imaging;
using QRCoder;
using Qinghe.Core;
using Path = System.Windows.Shapes.Path;

namespace Qinghe.Desktop;

internal static class Ui
{
    public static readonly FontFamily Chinese = new("Microsoft YaHei UI");
    public static readonly FontFamily Numbers = new("Segoe UI, Microsoft YaHei UI");
    public static readonly FontFamily Mono = new("Consolas, Microsoft YaHei UI");
    public static readonly Thickness Zero = new(0);
    public const string Clear = "Transparent";
    public static readonly Dictionary<string,(string Day,string Night)> Palette = new()
    {
        ["Background"]=("#F5F8F8","#111B1D"), ["Surface"]=("#FFFFFF","#1B282B"), ["Sidebar"]=("#FFFFFF","#182426"),
        ["Subtle"]=("#F2F7F6","#243538"), ["Ink"]=("#172E31","#EAF1F0"), ["Muted"]=("#667B80","#A1B5B9"),
        ["Line"]=("#DFE8E7","#35474B"), ["Hairline"]=("#EAF0EF","#2B3B3E"), ["Accent"]=("#008B72","#46D7B1"),
        ["AccentInk"]=("#007C66","#60E3C3"), ["Primary"]=("#078672","#087E6C"), ["Mint"]=("#E3F6EF","#18443E"),
        ["SoftMint"]=("#F0FAF6","#173630"), ["Pale"]=("#D0F1E7","#27564C"), ["Focus"]=("#5ABFAE","#62D3B5"),
        ["Orange"]=("#CE7532","#FFAF72"), ["Peach"]=("#FFF2E4","#4C3324"), ["Rose"]=("#CD5656","#F98989"),
        ["Pink"]=("#FCEDEC","#4D2D35"), ["Blue"]=("#4278BF","#8FBFFF"), ["Sky"]=("#EAF3FF","#253952"),
        ["Purple"]=("#8766CB","#C2A3FF"), ["Lavender"]=("#F1EDFB","#3D3154"), ["White"]=("#FFFFFF","#FFFFFF"),
        ["Green"]=("#17B18D","#32D1AF"), ["Faint"]=("#93A4A6","#859C9F"), ["Dusk"]=("#143F3A","#D3ECE4")
    };
    public static void Theme(bool dark)
    {
        foreach(var (key,pair) in Palette) Application.Current.Resources[key]=Solid(dark?pair.Night:pair.Day);
    }
    public static SolidColorBrush Solid(string hex)
    {
        var b=new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }
    public static Brush B(string key) => key==Clear ? Brushes.Transparent : key.StartsWith('#') ? Solid(key) :
        (Brush)Application.Current.FindResource(key);
    public static T Place<T>(this T item, double left=0,double top=0,double right=0,double bottom=0) where T:FrameworkElement
    {
        item.Margin=new Thickness(left,top,right,bottom);
        return item;
    }
    public static T Align<T>(this T item,HorizontalAlignment x,VerticalAlignment y=VerticalAlignment.Center) where T:FrameworkElement
    {
        item.HorizontalAlignment=x; item.VerticalAlignment=y; return item;
    }
    public static T At<T>(this T item,Grid parent,int col=0,int row=0,int span=1) where T:UIElement
    {
        Grid.SetColumn(item,col); Grid.SetRow(item,row); Grid.SetColumnSpan(item,span);parent.Children.Add(item);return item;
    }
    public static T Into<T>(this T item,Panel parent) where T:UIElement { parent.Children.Add(item);return item; }
    private static GridLength Dim(double dim) => dim switch
    {
        0 => GridLength.Auto, <0 => new GridLength(-dim,GridUnitType.Star), _ => new GridLength(dim)
    };
    public static Grid GridOf(double[]? columns=null,double[]? rows=null)
    {
        var g=new Grid();
        if(columns!=null) foreach(var size in columns) g.ColumnDefinitions.Add(new ColumnDefinition {Width=Dim(size)});
        if(rows!=null) foreach(var size in rows) g.RowDefinitions.Add(new RowDefinition {Height=Dim(size)});
        return g;
    }
    public static StackPanel Row(params UIElement[] elements)
    {
        var p=new StackPanel {Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
        foreach(var el in elements) p.Children.Add(el);
        return p;
    }
    public static StackPanel Stack(params UIElement[] elements)
    {
        var p=new StackPanel();
        foreach(var el in elements) p.Children.Add(el);
        return p;
    }
    public static TextBlock Txt(string text,double size=14,string color="Ink",bool bold=false,bool wrap=false) => new()
    {
        Text=text,FontFamily=Chinese,FontSize=size,FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,
        Foreground=B(color),TextTrimming=wrap?TextTrimming.None:TextTrimming.CharacterEllipsis,
        TextWrapping=wrap?TextWrapping.Wrap:TextWrapping.NoWrap,VerticalAlignment=VerticalAlignment.Center
    };
    public static TextBlock Num(string text,double size=14,string color="Ink",bool bold=false,bool mono=false)
    {
        var t=Txt(text,size,color,bold);
        t.FontFamily=mono?Mono:Numbers;
        Typography.SetNumeralAlignment(t, FontNumeralAlignment.Tabular); return t;
    }
    public static Border Box(UIElement? inner=null,string fill="Surface",double radius=14,double pad=0,string? line=null)
        => new(){ Background=B(fill), CornerRadius=new CornerRadius(radius), Padding=new Thickness(pad), Child=inner,
            BorderBrush=line==null?null:B(line), BorderThickness=new Thickness(line==null?0:1)};
    public static Border Rule() => new() {Height=1, Background=B("Hairline")};
    public static Border Dot(string color,double size=7) =>
        new(){Width=size,Height=size,VerticalAlignment=VerticalAlignment.Center,Background=B(color),CornerRadius=new CornerRadius(size)};
    public static Border Pill(string value,string fg="AccentInk",string bg="Mint",string? icon=null)
    {
        var row=Row();
        if(icon!=null) Ico(icon,fg,14).Place(right:5).Into(row);
        Txt(value,12,fg,true).Into(row);
        var border=Box(row,bg,7).Align(HorizontalAlignment.Left);
        border.Padding=new Thickness(9,4,9,4);
        return border;
    }
    public static Button Btn(string caption,Action onClick,string kind="default",string? icon=null,double height=38)
    {
        string fg=kind switch { "primary" or "danger"=>"White","link" or "soft"=>"AccentInk",
            "remove"=>"Rose","ghost"=>"Muted",_=>"Ink"};
        string bg=kind switch { "primary"=>"Primary","danger"=>"Rose","soft"=>"Mint",
            "link" or "remove" or "ghost"=>Clear,_=>"Surface"};
        var content=Row();
        if (icon!=null) Ico(icon,fg,17).Place(right:caption.Length>0?7:0).Into(content);
        if (caption.Length>0) Txt(caption,14,fg,kind is "primary" or "danger" or "soft").Into(content);
        var btn=new Button { Background=B(bg),Content=content,Height=height,MinHeight=height,BorderThickness=new Thickness(kind=="default"?1:0),
            Padding=new Thickness(caption.Length==0?0:kind is "ghost" or "link" or "remove"?7:16,0,caption.Length==0?0:kind is "ghost" or "link" or "remove"?7:16,0) };
        if(caption=="") btn.Width=height;
        AutomationProperties.SetName(btn,caption);
        btn.Click+=(_,_)=>onClick(); return btn;
    }
    public static Button IconBtn(string icon,string tip,Action click,string kind="ghost",double size=34)
    {
        var btn=Btn("",click,kind,icon,size);
        btn.ToolTip=tip;AutomationProperties.SetName(btn,tip);return btn;
    }
    public static ComboBox Combo(IEnumerable<string> items,int index,Action<int> changed,string name)
    {
        var c=new ComboBox {ItemsSource=items.ToArray(),SelectedIndex=index,FontSize=13,FontFamily=Chinese};
        AutomationProperties.SetName(c,name);
        c.SelectionChanged+=(_,_)=>{if(c.SelectedIndex>=0)changed(c.SelectedIndex);};return c;
    }
    public static ScrollViewer Scroll(UIElement child)=> new(){ Content=child,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,PanningMode=PanningMode.VerticalOnly };
    public static FrameworkElement Ico(string key,string color="Muted",double size=20)
    {
        var canvas=new Canvas{Width=24,Height=24,IsHitTestVisible=false};
        var path=new Path {Data=Geometry.Parse(Icons[key]),Stroke=B(color),StrokeThickness=1.8,StrokeStartLineCap=PenLineCap.Round,
            StrokeEndLineCap=PenLineCap.Round,StrokeLineJoin=PenLineJoin.Round};
        canvas.Children.Add(path);
        return new Viewbox{Width=size,Height=size,Child=canvas,VerticalAlignment=VerticalAlignment.Center};
    }
    public static Border IconBox(string icon,string fg="AccentInk",string bg="Mint",double size=40)
    {
        var b=Box(Ico(icon,fg,size*.52),bg,size*.29);
        b.Width=b.Height=size;return b;
    }
    public static FrameworkElement Art(string key,double width=double.NaN,double height=double.NaN)
    {
        var view=(FrameworkElement)Application.Current.FindResource(key);
        view.Width=width;view.Height=height;return view;
    }
    public static BitmapSource Qr(Invitation offer)
    {
        using var generator=new QRCodeGenerator();
        using var data=generator.CreateQrCode(offer.Link,QRCodeGenerator.ECCLevel.M);
        using var encoder=new PngByteQRCode(data);
        var bytes=encoder.GetGraphic(8,true);
        using var stream=new MemoryStream(bytes,false);
        var img=new BitmapImage();
        img.BeginInit(); img.CacheOption=BitmapCacheOption.OnLoad; img.StreamSource=stream; img.EndInit();
        img.Freeze();return img;
    }
    public static string Money(long cents,bool hidden,bool signed=false,bool income=false,bool yuan=true)
    {
        if(hidden) return "••••••";
        return (signed?(income?"+":"−"):cents<0?"−":"")+(yuan?"¥ ":"")+Math.Abs(cents/100m).ToString("N2",CultureInfo.InvariantCulture);
    }
    public static string LocalTime(long ms,string format="yyyy-MM-dd HH:mm") =>
        DateTimeOffset.FromUnixTimeMilliseconds(ms).ToLocalTime().ToString(format);
    private static readonly Dictionary<string,string> Icons=new()
    {
        ["bills"]="M5 3 H18 Q20 3 20 5 V21 L16 19 12 21 8 19 4 21 V5 Q4 3 5 3 Z M8 8 H16 M8 12 H13",
        ["stats"]="M4 19 V12 Q4 11 5 11 H7 Q8 11 8 12 V19 Q8 20 7 20 H5 Q4 20 4 19 Z M11 19 V5 Q11 4 12 4 H14 Q15 4 15 5 V19 Q15 20 14 20 H12 Q11 20 11 19 Z M18 20 H21 V9 H18",
        ["devices"]="M11 16 H4 Q2 16 2 14 V5 Q2 3 4 3 H18 Q20 3 20 5 V7 M8 16 V20 M5 20 H11 M15 9 H20 Q22 9 22 11 V20 Q22 22 20 22 H15 Q13 22 13 20 V11 Q13 9 15 9 Z M17 19 H18",
        ["settings"]="M10 2 H14 L15 5 L17 6 L20 5 L22 9 L20 11 V13 L22 15 L20 19 L17 18 L15 19 L14 22 H10 L9 19 L7 18 L4 19 L2 15 L4 13 V11 L2 9 L4 5 L7 6 L9 5 Z M15.5 12 A3.5 3.5 0 1 0 8.5 12 A3.5 3.5 0 1 0 15.5 12 Z",
        ["phone"]="M7 2 H17 Q19 2 19 4 V20 Q19 22 17 22 H7 Q5 22 5 20 V4 Q5 2 7 2 Z M10 18 H14",
        ["computer"]="M4 3 H20 Q22 3 22 5 V15 Q22 17 20 17 H4 Q2 17 2 15 V5 Q2 3 4 3 Z M12 17 V21 M8 21 H16",
        ["shield"]="M12 2 Q16 5 21 5 V11 Q21 18 12 22 Q3 18 3 11 V5 Q8 5 12 2 Z M8 12 L11 15 16 9",
        ["wifi"]="M2 8 Q12 -1 22 8 M5 12 Q12 5 19 12 M8 16 Q12 12 16 16 M11.5 20 H12.5",
        ["moon"]="M21 14 A9.5 9.5 0 0 1 10 3 A9.5 9.5 0 1 0 21 14 Z",
        ["sun"]="M17 12 A5 5 0 1 0 7 12 A5 5 0 1 0 17 12 Z M12 1 V3 M12 21 V23 M1 12 H3 M21 12 H23 M4 4 L6 6 M18 18 L20 20 M4 20 L6 18 M18 6 L20 4",
        ["eye"]="M2 12 Q12 -3 22 12 Q12 27 2 12 Z M15 12 A3 3 0 1 0 9 12 A3 3 0 1 0 15 12 Z",
        ["hide"]="M3 3 L21 21 M9 6 Q16 3 22 12 Q21 14 18 16 M6 8 L2 12 Q8 21 15 18 M10 10 A3 3 0 0 0 14 14",
        ["refresh"]="M20 10 A8 8 0 0 0 6 6 L3 9 M3 4 V9 H8 M4 14 A8 8 0 0 0 18 18 L21 15 M21 20 V15 H16",
        ["right"]="M9 5 L16 12 9 19",["left"]="M15 5 L8 12 15 19",["down"]="M6 9 L12 15 18 9",
        ["arrow"]="M3 12 H21 M14 5 L21 12 14 19",
        ["plus"]="M5 12 H19 M12 5 V19",["close"]="M5 5 L19 19 M5 19 L19 5",["min"]="M4 12 H20",
        ["max"]="M5 5 H19 V19 H5 Z",["restore"]="M4 8 H16 V20 H4 Z M8 8 V4 H20 V16 H16",
        ["copy"]="M10 8 H19 Q21 8 21 10 V20 Q21 22 19 22 H10 Q8 22 8 20 V10 Q8 8 10 8 Z M4 16 Q2 16 2 14 V4 Q2 2 4 2 H14 Q16 2 16 4",
        ["scan"]="M3 9 V5 Q3 3 5 3 H9 M15 3 H19 Q21 3 21 5 V9 M3 15 V19 Q3 21 5 21 H9 M15 21 H19 Q21 21 21 19 V15 M3 12 H21",
        ["check"]="M4 12 L10 18 20 6",
        ["help"]="M22 12 A10 10 0 1 0 2 12 A10 10 0 1 0 22 12 Z M9 9 C9 5 16 5 15 10 Q15 11 13 12 Q12 13 12 14 M12 17 V17.4",
        ["info"]="M22 12 A10 10 0 1 0 2 12 A10 10 0 1 0 22 12 Z M12 11 V16 M12 7 V7.5",
        ["lock"]="M6 10 H18 Q20 10 20 12 V19 Q20 21 18 21 H6 Q4 21 4 19 V12 Q4 10 6 10 Z M7 10 V7 A5 5 0 0 1 17 7 V10 M12 14 V17",
        ["clock"]="M22 12 A10 10 0 1 0 2 12 A10 10 0 1 0 22 12 Z M12 6 V12 L16 14",
        ["search"]="M18 10.5 A7.5 7.5 0 1 0 3 10.5 A7.5 7.5 0 1 0 18 10.5 Z M16 16 L21 21",
        ["calendar"]="M5 5 H19 Q21 5 21 7 V19 Q21 21 19 21 H5 Q3 21 3 19 V7 Q3 5 5 5 Z M7 3 V7 M17 3 V7 M3 10 H21 M8 14 H9 M14 14 H15 M8 17 H9",
        ["income"]="M5 18 L18 5 M7 5 H18 V16",["expense"]="M18 5 L5 18 M5 7 V18 H16",
        ["balance"]="M20 8 V5 Q20 3 18 3 H5 Q2 3 2 6 V18 Q2 21 5 21 H20 Q22 21 22 19 V10 Q22 8 20 8 H5 Q2 8 2 5 M22 12 H16 Q14 12 14 14 Q14 16 16 16 H22",
        ["image"]="M5 3 H19 Q21 3 21 5 V19 Q21 21 19 21 H5 Q3 21 3 19 V5 Q3 3 5 3 Z M3 17 L9 11 15 17 M13 15 L17 11 21 15 M16 7 H16.5",
        ["power"]="M12 2 V12 M6 5 A9 9 0 1 0 18 5",
        ["edit"]="M4 16 L16 4 Q18 2 20 4 Q22 6 20 8 L8 20 3 21 Z M14 6 L18 10",
        ["tag"]="M3 3 H12 L22 13 13 22 3 12 Z M8 8 A1 1 0 1 0 6 8 A1 1 0 1 0 8 8 Z",
        ["leaf"]="M21 3 Q2 3 5 16 Q20 23 21 3 Z M3 21 L15 9",
        ["expand"]="M4 10 V4 H10 M14 4 H20 V10 M4 14 V20 H10 M14 20 H20 V14"
    };
}
