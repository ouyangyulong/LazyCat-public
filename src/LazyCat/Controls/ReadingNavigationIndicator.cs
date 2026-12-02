using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using LazyCat.Core;

namespace LazyCat.Controls;

// One layout slot for a page label or a warning; status never changes its width.
public sealed class ReadingNavigationIndicator:Control
{
    public static readonly StyledProperty<string> LabelProperty=AvaloniaProperty.Register<ReadingNavigationIndicator,string>(nameof(Label),"");
    public static readonly StyledProperty<ReadingTargetStatus> StatusProperty=AvaloniaProperty.Register<ReadingNavigationIndicator,ReadingTargetStatus>(nameof(Status));
    public static readonly StyledProperty<IBrush> ForegroundProperty=AvaloniaProperty.Register<ReadingNavigationIndicator,IBrush>(nameof(Foreground),Brushes.Gray);
    public string Label {get=>GetValue(LabelProperty);set=>SetValue(LabelProperty,value);}
    public ReadingTargetStatus Status {get=>GetValue(StatusProperty);set=>SetValue(StatusProperty,value);}
    public IBrush Foreground {get=>GetValue(ForegroundProperty);set=>SetValue(ForegroundProperty,value);}
    static ReadingNavigationIndicator(){AffectsMeasure<ReadingNavigationIndicator>(LabelProperty);AffectsRender<ReadingNavigationIndicator>(LabelProperty,StatusProperty,ForegroundProperty);}
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if(change.Property==StatusProperty||change.Property==LabelProperty)
            Avalonia.Automation.AutomationProperties.SetName(this,Status switch{ReadingTargetStatus.Invalid=>"目录目标失效",ReadingTargetStatus.Unavailable=>"暂时无法打开",_=>Label});
    }
    private FormattedText Text()=>new(Label??"",CultureInfo.InvariantCulture,FlowDirection.LeftToRight,Typeface.Default,11,Foreground);
    protected override Size MeasureOverride(Size availableSize)=>new(Math.Max(32,Text().Width),Math.Max(14,Text().Height));
    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if(Status==ReadingTargetStatus.None){var text=Text();context.DrawText(text,new(Math.Max(0,Bounds.Width-text.Width),(Bounds.Height-text.Height)/2));return;}
        var x=Math.Max(0,Bounds.Width-14);var y=(Bounds.Height-14)/2;
        var shape=new StreamGeometry();using(var path=shape.Open())
        {path.BeginFigure(new(x+7,y+1),true);path.LineTo(new(x+14,y+13));path.LineTo(new(x,y+13));path.EndFigure(true);}
        var fill=Status==ReadingTargetStatus.Invalid?Brush.Parse("#D32F2F"):Brush.Parse("#F1C232");
        var ink=Status==ReadingTargetStatus.Invalid?Brushes.White:Brushes.Black;
        context.DrawGeometry(fill,null,shape);context.DrawLine(new Pen(ink,1.5),new(x+7,y+5),new(x+7,y+9));context.DrawEllipse(ink,null,new(x+7,y+11),.8,.8);
    }
}
