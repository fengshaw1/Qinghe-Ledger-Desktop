using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Input;
using Qinghe.Core;
using static Qinghe.Desktop.Ui;

namespace Qinghe.Desktop;

internal sealed partial class MainWindow
{
    private readonly string[] _rainbow=["#10AA8A","#EFAB54","#6897E3","#9D87DA","#F38A78","#4CBCD0","#8EBF61","#DB84AF"];
    private Grid StatTitle(string text,string note)
    {
        var head=GridOf([-1,0]);
        Txt(text,16,"Ink",true).At(head);Txt(note,12,"Muted").At(head,1);return head;
    }
    private UIElement StatsPage()
    {
        var shell=PageShell(DateBar(true));
        if(_vm.Data is not { } data)
        {
            Loading().At(shell,0,1);((FrameworkElement)shell.Children[1]).Place(top:17);
            return shell;
        }
        var body=Stack();
        SummaryCards(data.Stats.Overall).Place(top:_compact?12:17).Into(body);
        bool income=_vm.IncomeStats;
        var head=GridOf([-1,0]).Place(0,14,0,14).Into(body);
        Row(Txt("收支分析",17,"Ink",true),
            Txt($"共 {data.Stats.Overall.Count:N0} 笔",13,"Muted").Place(left:12)).At(head);
        var choices=Row().At(head,1);
        foreach(bool part in new[]{false,true})
            Btn(part?"收入":"支出",()=>{_vm.IncomeStats=part;Render();},income==part?"soft":"default",height:33).Place(left:6).Into(choices);
        long Amount(Totals total)=>income?total.Income:total.Expense;
        var all=Amount(data.Stats.Overall);
        string what=income?"收入":"支出";
        var trend=Stack();
        StatTitle(what+"趋势",_vm.Range.Days<=62?"按日 · 点击查看当日":"按月 · 点击查看当月").Into(trend);
        if(all==0)
            Txt("这段时间没有"+what+"记录",14,"Muted").Align(CenterX).Place(top:42,bottom:42).Into(trend);
        else if(P.Hidden)
            Txt("金额已隐藏",14,"Muted").Align(CenterX).Place(top:42,bottom:42).Into(trend);
        else Trend(data,Amount).Place(top:10).Into(trend);
        Box(trend,"Surface",14,_compact?16:20,"Line").Into(body);
        var breakdown=GridOf([-1,15,-1]).Place(top:15).Into(body);
        var categories=data.Stats.Categories.Where(c=>c.Key.Kind==(income?"income":"expense") && Amount(c.Value)>0)
            .Select(c=>(Id:c.Key.Id,Name:data.Meta.CategoryName(c.Key.Id,c.Key.Kind),Value:Amount(c.Value))).OrderByDescending(c=>c.Value).ToList();
        var tags=data.Stats.Tags.Select(t=>(Id:t.Key,Name:data.Meta.TagName(t.Key),Value:Amount(t.Value))).Where(t=>t.Value>0).OrderByDescending(t=>t.Value).ToList();
        Ranking("分类占比",categories,all,true).At(breakdown);
        Ranking("标签排行",tags,all,false).At(breakdown,2);
        var dates=data.Stats.Daily.Where(d=>d.Value.Count>0 || d.Value.Income>0 || d.Value.Expense>0)
            .OrderByDescending(d=>d.Key).ToArray();
        if(dates.Length>0)
        {
            var daily=Stack();
            StatTitle("每日明细","点击日期查看当天统计").Place(bottom:12).Into(daily);
            var columns=GridOf([-1,90,-1,-1,-1]).Into(daily);
            foreach(var (label,pos) in new[]{"日期","支出笔数","支出","收入","结余"}.Select((s,i)=>(s,i)))
                Txt(label,13,"Muted").Align(pos==0?LeftX:RightX).At(columns,pos);
            var rows=Stack().Into(daily);
            int shown=0;
            var load=Btn("显示更多日期",()=>{},"link","down",33).Align(CenterX).Place(top:8).Into(daily);
            void MoreDates()
            {
                int end=Math.Min(dates.Length,shown+31);
                for(;shown<end;shown++)
                {
                    var (date,total)=dates[shown];
                    var day=GridOf([-1,90,-1,-1,-1]).Place(top:7).Into(rows);
                    Btn(date.ToString("yyyy-MM-dd"),()=>ChangePeriod(new(date,date)),"link",height:31).Align(LeftX).At(day);
                    Num(total.ExpenseCount.ToString(),14,"Muted").Align(RightX).At(day,1);
                    Num(Money(total.Expense,P.Hidden),14).Align(RightX).At(day,2);
                    Num(Money(total.Income,P.Hidden),14,"AccentInk").Align(RightX).At(day,3);
                    Num(Money(total.Balance,P.Hidden),14,"Ink",true).Align(RightX).At(day,4);
                }
                load.Visibility=shown>=dates.Length?Visibility.Collapsed:Visibility.Visible;
            }
            load.Click+=(_,_)=>MoreDates();MoreDates();
            Box(daily,"Surface",14,20,"Line").Place(top:15,bottom:4).Into(body);
        }
        Scroll(body).At(shell,0,1);
        return shell;
    }
    private FrameworkElement Trend(LedgerSnapshot data,Func<Totals,long> amount)
    {
        bool month=data.Period.Days>62;
        var series=data.Stats.Daily.GroupBy(x=>month?new DateOnly(x.Key.Year,x.Key.Month,1):x.Key)
            .Select(g=>(Date:g.Key,Value:g.Sum(x=>amount(x.Value)))).OrderBy(x=>x.Date).ToArray();
        var canvas=new Canvas{Height=_compact?133:158,Background=Brushes.Transparent,ClipToBounds=true};
        canvas.SizeChanged+=(_,_)=>
        {
            canvas.Children.Clear();
            int count=series.Length;
            if(count==0 || canvas.ActualWidth<170)return;
            var top=Math.Max(1,series.Max(s=>s.Value));
            double w=canvas.ActualWidth,h=canvas.ActualHeight-28,unit=(w-80)/count;
            string Compact(long cents)
            {
                decimal num=cents/100m;
                return num>=10000?(num/10000).ToString("0.##")+"万":num.ToString("0.##");
            }
            for(int i=0;i<=3;i++)
            {
                double y=h-(h-13)*i/3;
                new Line{X1=76,X2=w-2,Y1=y,Y2=y,Stroke=B("Line"),StrokeDashArray=i==0?null:new DoubleCollection([3,4])}.Into(canvas);
                var mark=Num(Compact((long)Math.Round(top*(i/3m))),11.5,"Muted").Into(canvas);
                mark.TextAlignment=TextAlignment.Right;mark.Width=63;Canvas.SetTop(mark,y-8);
            }
            double barWidth=Math.Max(.7,Math.Min(unit*.55,30));
            int step=Math.Max(1,(int)Math.Ceiling(61/unit));
            if(count>2*w)
            {
                // Many years of data: draw a peak for each available pixel.
                var marks=new Dictionary<int,double>();
                for(int i=0;i<count;i++)
                {
                    int x=(int)(i*unit+76);
                    marks[x]=Math.Max(marks.GetValueOrDefault(x),(double)series[i].Value/top*(h-13));
                }
                foreach(var (x,y) in marks)new Line{X1=x,X2=x,Y1=h-y,Y2=h,Stroke=B("Green")}.Into(canvas);
            }
            for(int i=0;i<count;i++)
            {
                var point=series[i];double x=76+unit*(i+.5);
                double barHeight=(double)point.Value/top*(h-13);
                var period=month?Period.Month(point.Date):new Period(point.Date,point.Date);
                var caption=point.Date.ToString(month?"yyyy-MM":"M/d");
                if(count<=2*w)
                {
                    if(point.Value>0)
                    {
                        var bar=new Rectangle{Width=barWidth,Height=Math.Max(2,barHeight),RadiusX=Math.Min(4,barWidth/3),RadiusY=3,
                            Fill=B(_vm.IncomeStats?"Green":"#E8A250")}.Into(canvas);
                        Canvas.SetTop(bar,h-bar.Height);Canvas.SetLeft(bar,x-barWidth/2);
                    }
                    var hit=new Border{Width=unit,Height=h+5,Background=Brushes.Transparent,Cursor=Cursors.Hand,
                        ToolTip=caption+"    "+Money(point.Value,false)}.Into(canvas);
                    hit.MouseLeftButtonUp+=(_,_)=>ChangePeriod(period);
                    hit.MouseEnter+=(_,_)=>hit.Background=Solid("#1000A780");hit.MouseLeave+=(_,_)=>hit.Background=Brushes.Transparent;
                    Canvas.SetLeft(hit,x-unit/2);
                }
                if(i%step==0)
                {
                    var label=Num(caption,11.5,"Muted").Into(canvas);
                    label.Width=58;label.TextAlignment=TextAlignment.Center;
                    Canvas.SetLeft(label,Math.Min(w-58,x-29));Canvas.SetTop(label,h+7);
                }
            }
        };
        return canvas;
    }
    private UIElement Ranking(string title,List<(string Id,string Name,long Value)> groups,long total,bool category)
    {
        var list=Stack();
        StatTitle(title,category?"点击分类查看账单":"多标签分别统计").Place(bottom:10).Into(list);
        if(groups.Count==0)
        {
            Txt(category?"暂无分类数据":"暂无标签数据",14,"Muted").Align(CenterX).Place(0,22,0,23).Into(list);
        }
        var lines=Stack().Into(list);
        var more=Btn("展开全部",()=>{},"link","down",32).Align(CenterX).Place(top:7).Into(list);
        more.Visibility=groups.Count<=5?Visibility.Collapsed:Visibility.Visible;
        void Fill(int max)
        {
            lines.Children.Clear();
            int i=0;
            foreach(var (id,name,value) in groups.Take(max))
            {
                var ink=_rainbow[i%_rainbow.Length];
                var description="查看"+(category?"分类":"标签")+"「"+name+"」的账单";
                var inspect=Btn(description,()=>
                {
                    _lastSearch=null;_ledgerOffset=0;
                    _vm.InspectBills(new BillFilter(_vm.IncomeStats?"income":"expense",category?id:null,category?null:id));
                },"ghost",height:P.Hidden?32:43).Into(lines);
                inspect.HorizontalContentAlignment=HorizontalAlignment.Stretch;
                inspect.Padding=new Thickness(2,3,2,3);inspect.ToolTip=description;
                var line=GridOf([16,-1,0,0],rows:[0,0]);
                inspect.Content=line;
                Dot(ink,8).Align(LeftX).At(line);
                Txt(name,13,"Ink",true).Place(right:10).At(line,1);
                Num(Money(value,P.Hidden),14,"Ink",true).At(line,2);
                double part=total==0?0:Math.Min(1,(double)value/total);
                if(category)
                {
                    var percent=Num(P.Hidden?"•••":part.ToString("0.#%"),13,"Muted");
                    percent.Width=60;percent.TextAlignment=TextAlignment.Right;percent.At(line,3);
                }
                if(!P.Hidden)
                {
                    var share=new Grid();
                    share.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(part,GridUnitType.Star)});
                    share.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1-part,GridUnitType.Star)});
                    Box(null,ink,3).At(share);
                    var rail=Box(share,"Subtle",3).Place(top:8).At(line,1,1,3);
                    rail.Height=5;
                }
                i++;
            }
        }
        Fill(5);
        more.Click+=(_,_)=>{Fill(groups.Count);more.Visibility=Visibility.Collapsed;};
        return Box(list,"Surface",14,_compact?16:20,"Line");
    }
}
