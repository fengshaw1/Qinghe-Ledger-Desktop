using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Qinghe.Core;
using static Qinghe.Desktop.Ui;

namespace Qinghe.Desktop;

internal sealed partial class MainWindow
{
    private Grid DateBar(bool stats=false)
    {
        var r=_vm.Range;
        var bar=GridOf([0,-1,0]);
        var header=Row(Txt(stats?"统计":"账单",_compact?23:26,"Ink",true)).At(bar);
        var isMonth=Period.Month(r.Start)==r;
        var isDay=r.Start==r.End;
        var today=DateOnly.FromDateTime(DateTime.Today);
        void Move(int direction)
        {
            try
            {
                var newPeriod=isMonth ? Period.Month(r.Start.AddMonths(direction)) :
                    new Period(r.Start.AddDays(direction*r.Days),r.End.AddDays(direction*r.Days));
                ChangePeriod(newPeriod);
            }
            catch(ArgumentOutOfRangeException){Toast("已超出日历范围。");}
        }
        var tools=Row().Align(LeftX).Place(left:20).At(bar,1);
        IconBtn("left",isMonth?"上个月":isDay?"前一天":"上一时段",()=>Move(-1),"default",36).Into(tools);
        var picker=Btn(r.Label,RangePicker,"default","calendar",36).Place(7,0,7,0).Into(tools);
        picker.Padding=new Thickness(11,0,11,0);
        IconBtn("right",isMonth?"下个月":isDay?"后一天":"下一时段",()=>Move(1),"default",36).Into(tools);
        if(r!=Period.Month(today))Btn("本月",()=>ChangePeriod(Period.Month(today)),"link",height:34).Place(left:4).Into(tools);
        var ops=Row().At(bar,2);
        if(stats)
        {
            Btn("按日查看",()=>RangePicker(true),"default","calendar",36).Place(right:10).Into(ops);
        }
        var refresh=Btn("刷新",()=>{_ledgerOffset=0;_=_vm.LoadAsync();},"default","refresh",36).Into(ops);
        refresh.IsEnabled=!_vm.Reading;
        return bar;
    }
    private void ChangePeriod(Period period)
    {
        _ledgerOffset=0;_lastSearch=null;
        _vm.SelectRange(period);
    }
    private void RangePicker(bool dayOnly)
    {
        var current=_vm.Range;
        var start=new TextBox{Text=current.From,MaxLength=10};
        var end=new TextBox{Text=current.To,MaxLength=10};
        AutomationProperties.SetName(start,dayOnly?"日期":"开始日期");
        AutomationProperties.SetName(end,"结束日期");
        var sections=Stack();
        var now=DateOnly.FromDateTime(DateTime.Today);
        if(!dayOnly)
        {
            var quick=GridOf([-1,8,-1,8,-1]).Place(top:16).Into(sections);
            int pos=0;
            void Quick(string caption,Period period)
            {
                Btn(caption,()=>{CloseModal();ChangePeriod(period);},"soft",height:35).At(quick,pos);
                pos+=2;
            }
            Quick("本月",Period.Month(now));
            Quick("本年",new(new(now.Year,1,1),new(now.Year,12,31)));
            if(_vm.Data?.Meta.Range is { } full)Quick("全部日期",full);
            else Quick("今天",new(now,now));
        }
        var edit=GridOf(dayOnly?[-1]:[-1,14,-1]).Place(top:17).Into(sections);
        Stack(Txt(dayOnly?"查看日期":"开始日期",13,"Muted"),start.Place(top:7)).At(edit);
        if(!dayOnly)Stack(Txt("结束日期",13,"Muted"),end.Place(top:7)).At(edit,2);
        var tip=Txt("请输入日历日期，例如 2026-12-25。",13,"Muted",false,true).Place(top:10).Into(sections);
        if(!dayOnly && _vm.Data?.Meta.Range is { } range)
            Txt($"手机账本范围   {range.From} 至 {range.To}",13,"Muted",false,true).Place(top:7).Into(sections);
        void Apply()
        {
            if(!DateOnly.TryParseExact(start.Text,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var a) ||
                !DateOnly.TryParseExact(dayOnly?start.Text:end.Text,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var b) || b<a)
            {
                tip.Foreground=B("Rose");tip.Text="请检查日期格式和起止顺序。";return;
            }
            CloseModal();ChangePeriod(new(a,b));
        }
        var actions=GridOf([-1,10,-1]).Place(top:22).Into(sections);
        Btn("取消",CloseModal).At(actions);
        Btn("查看",Apply,"primary").At(actions,2);
        Modal(dayOnly?"按日查看":"选择日期范围",sections,460,true,true);
        start.Focus();start.SelectAll();
    }
    private void RangePicker()=>RangePicker(false);
    private Grid SummaryCards(Totals totals,bool filtered=false)
    {
        var g=GridOf([-1,_compact?11:16,-1,_compact?11:16,-1]);
        var period=_vm.Range;
        var prefix=filtered?"筛选":period.Start==period.End?"当日":period==Period.Month(period.Start)?"月度":"区间";
        if(!filtered && period==Period.Month(DateOnly.FromDateTime(DateTime.Today)))prefix="本月";
        void Card(int col,string title,long cents,string ico,string ink,string fill)
        {
            var card=GridOf([-1,0],[0,0]);
            Txt(title,_compact?13:14,"Muted").At(card);
            var icon=IconBox(ico,ink,fill,_compact?29:34).At(card,1);
            var n=Num(Money(cents,P.Hidden),_compact?24:29,col==4?"AccentInk":"Ink",true);
            var number=new Viewbox{Child=n,Stretch=Stretch.Uniform,StretchDirection=StretchDirection.DownOnly,
                HorizontalAlignment=LeftX,Height=_compact?34:40};
            number.Place(top:_compact?2:5).At(card,0,1,2);
            var surface=Box(card,col==4?"SoftMint":"Surface",14,0,col==4?"Pale":"Line").At(g,col);
            surface.Padding=new Thickness(_compact?16:21,_compact?11:15,_compact?16:21,_compact?12:17);
        }
        Card(0,prefix+"支出",totals.Expense,"expense","Orange","Peach");
        Card(2,prefix+"收入",totals.Income,"income","AccentInk","Mint");
        Card(4,prefix+"结余",totals.Balance,"balance","AccentInk","Pale");
        return g;
    }
    private UIElement Loading()
    {
        var state=Stack().Align(CenterX);
        if(_vm.ReadError is { } message)
        {
            IconBox("info","Orange","Peach",52).Align(CenterX).Into(state);
            Txt(message,14,"Muted",false,true).Align(CenterX).Place(top:15).Into(state);
            Btn("重新读取",()=>_=_vm.LoadAsync(),"primary","refresh").Align(CenterX).Place(top:16).Into(state);
        }
        else
        {
            _progressText=Txt("正在读取手机账本…",14,"Muted").Align(CenterX).Into(state);
            var progress=new ProgressBar{IsIndeterminate=true,Foreground=B("Accent"),Background=B("Mint"),BorderThickness=Zero,Height=4,Width=206};
            progress.Place(top:18).Into(state);
        }
        return Box(state,"Surface",15,20,"Line");
    }
    private Grid FiltersBar(LedgerSnapshot snapshot)
    {
        var meta=snapshot.Meta;var f=_vm.Filters;
        var filters=GridOf([-1,9,-1.27,9,-1.08,9,-1.88,0]);
        var categories=meta.Categories.Where(c=>f.Kind==null || c.Kind==f.Kind).ToList();
        var tags=meta.Tags.ToList();
        void Filter(BillFilter next)
        {
            _ledgerOffset=0;
            _lastSearch=null;_vm.ApplyFilter(next);
        }
        var kinds=new string?[]{null,"expense","income"};
        Combo(["全部收支","支出","收入"],Array.IndexOf(kinds,f.Kind),i=>Filter(f with{Kind=kinds[i],CategoryId=null}),"收支类型").At(filters);
        var labels=categories.Select(cat=>
        {
            var prefix=categories.Any(c=>c.Id!=cat.Id && c.Name==cat.Name) || categories.Count(c=>c.Id==cat.Id)>1;
            return (prefix?(cat.Kind=="income"?"收入 · ":"支出 · "):"")+cat.Name+(cat.Historical?"（历史）":"");
        });
        Combo(labels.Prepend("全部分类"),categories.FindIndex(c=>c.Id==f.CategoryId)+1,i=>
        {
            var choice=i>0?categories[i-1]:null;
            var kind=choice!=null && categories.Count(c=>c.Id==choice.Id)>1?choice.Kind:f.Kind;
            Filter(f with{CategoryId=choice?.Id,Kind=kind});
        },"按分类筛选").At(filters,2);
        Combo(tags.Select(t=>t.Name).Prepend("全部标签"),tags.FindIndex(t=>t.Id==f.TagId)+1,
            i=>Filter(f with{TagId=i>0?tags[i-1].Id:null}),"按标签筛选").At(filters,4);
        var note=GridOf([-1,0]).At(filters,6);
        var search=new TextBox{Text=_lastSearch??f.Search??"",MaxLength=512,FontSize=13}.At(note,0,0,2);
        AutomationProperties.SetName(search,"搜索备注");
        search.Padding=new Thickness(11,5,38,5);
        var placeholder=Txt("搜索备注",13,"Faint").Place(left:13).At(note);
        placeholder.IsHitTestVisible=false;
        placeholder.Visibility=string.IsNullOrEmpty(search.Text)?Visibility.Visible:Visibility.Hidden;
        search.TextChanged+=(_,_)=>{_lastSearch=search.Text;placeholder.Visibility=string.IsNullOrEmpty(search.Text)?Visibility.Visible:Visibility.Hidden;};
        void Submit(){Filter(f with{Search=search.Text.Trim()});}
        search.KeyDown+=(_,e)=>{if(e.Key==Key.Enter){e.Handled=true;Submit();}};
        IconBtn("search","搜索所选日期范围内的备注",Submit,"ghost",32).Place(right:3).At(note,1);
        if(f.Active)Btn("清除筛选",()=>Filter(new()),"link",height:34).Place(left:6).At(filters,7);
        return filters;
    }
    private static Grid BillColumns(bool narrow,bool compact,bool dates)
    {
        var grid=GridOf(narrow ? [dates?100:73,59,-1.24,-1.16,0,108] :
            [dates?110:compact?84:112,compact?68:81,-1.2,-1.2,-1.57,compact?115:141]);
        grid.Margin=new Thickness(compact?12:21,0,compact?14:22,0);
        return grid;
    }
    private static string JoinedTags(Bill row,LedgerMeta meta) => string.Join(" · ",row.Tags.Select(meta.TagName));
    private UIElement BillLine(Bill item,LedgerSnapshot data,bool narrow,bool dates)
    {
        var meta=data.Meta;
        var line=BillColumns(narrow,_compact,dates);
        line.Height=_compact?47:54;
        var date=dates?item.Day.ToString("yyyy-MM-dd"):$"{item.Day:M 月 d 日}";
        Txt(date,_compact?12:13,"Muted").At(line);
        Pill(item.Income?"收入":"支出",item.Income?"AccentInk":"Orange",item.Income?"Mint":"Peach").At(line,1);
        var cat=meta.Category(item.Category,item.Kind);
        var group=GridOf([0,-1]).Place(right:8).At(line,2);
        if(!string.IsNullOrEmpty(cat?.Emoji))
        {
            var emoji=Txt(cat.Emoji,16).Place(right:7).At(group);
            emoji.FontFamily=new FontFamily("Segoe UI Emoji, Microsoft YaHei UI");
            emoji.MaxWidth=24;
        }
        Txt(cat?.Name??"其他",14,"Ink",true).At(group,1);
        var tags=JoinedTags(item,meta);
        Txt(tags==""?"—":tags,13,tags==""?"Faint":"Muted").Place(right:9).At(line,3);
        if(!narrow)
        {
            var comment=GridOf([-1,0]).Place(right:9).At(line,4);
            Txt(string.IsNullOrWhiteSpace(item.Note)?"—":item.Note.ReplaceLineEndings(" "),13,item.Note==""?"Faint":"Ink").At(comment);
            if(item.PhotoCount>0)Row(Ico("image","Faint",14),Num(item.PhotoCount.ToString(),12,"Muted").Place(left:4)).Place(left:4).At(comment,1);
        }
        var money=Num(Money(item.Cents,P.Hidden,true,item.Income,false),_compact?15:16,item.Income?"AccentInk":"Ink",true);
        new Viewbox{Child=money,StretchDirection=StretchDirection.DownOnly,HorizontalAlignment=RightX,Height=25}.At(line,5);
        return line;
    }
    private sealed class BillList(Func<Bill,UIElement> row) : ListBox
    {
        protected override void PrepareContainerForItemOverride(DependencyObject element,object item)
        {
            base.PrepareContainerForItemOverride(element,item);
            if(element is ListBoxItem cell && item is Bill bill)
            {
                cell.Content=row(bill);
                AutomationProperties.SetName(cell,bill.Income?"收入账单":"支出账单");
            }
        }
        protected override void ClearContainerForItemOverride(DependencyObject element,object item)
        {
            if(element is ListBoxItem c)c.Content=null;
            base.ClearContainerForItemOverride(element,item);
        }
    }
    private static T? Descendant<T>(DependencyObject o) where T:DependencyObject
    {
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(o);i++)
        {
            var current=VisualTreeHelper.GetChild(o,i);
            if(current is T x)return x;
            var child=Descendant<T>(current);if(child!=null)return child;
        }
        return null;
    }
    private UIElement BillsPage()
    {
        var outer=PageShell(DateBar());
        if(_vm.Data is not { } data || _vm.Reading && _vm.Filters.Active)
        {
            Loading().At(outer,0,1);((FrameworkElement)outer.Children[1]).Place(top:17);
            return outer;
        }
        var filtered=_vm.Filters.Apply(data);
        var summary=_vm.Filters.Active ? Totals.For(filtered) : data.Stats.Overall;
        var area=GridOf(rows:[0,0,-1]).Place(top:_compact?12:18).At(outer,0,1);
        SummaryCards(summary,_vm.Filters.Active).At(area);
        FiltersBar(data).Place(top:_compact?12:18,bottom:_compact?12:16).At(area,0,1);
        var selected=_vm.SelectedBill!=null ? filtered.FirstOrDefault(b=>b.Id==_vm.SelectedBill):null;
        bool narrow=selected!=null;
        var content=GridOf(narrow?[-1,12,_compact?235:272]:[-1]).At(area,0,2);
        var table=GridOf(rows:[_compact?38:42,-1,_compact?42:50]);
        Box(table,"Surface",14,0,"Line").At(content);
        bool dates=data.Period.Start.Year!=data.Period.End.Year;
        var head=BillColumns(narrow,_compact,dates);
        var names=new[]{"日期","类型","分类","标签","备注","金额（元）"};
        for(int i=0;i<names.Length;i++)
        {
            if(i==4 && narrow)continue;
            var title=Txt(names[i],13,"Muted",true).At(head,i);
            if(i==5)title.TextAlignment=TextAlignment.Right;
        }
        Box(head,"Subtle",0).At(table).CornerRadius=new CornerRadius(14,14,0,0);
        if(filtered.Count==0)
        {
            var empty=Stack(IconBox("bills","AccentInk","Mint",43).Align(CenterX),
                Txt(_vm.Filters.Active?"没有符合筛选条件的账单":"这段时间还没有账单",15,"Muted",true).Place(top:12));
            if(_vm.Filters.Active)Btn("清除筛选",()=>_vm.ApplyFilter(new()),"link").Align(CenterX).Into(empty);
            else if(data.Meta.Range is { } full && !data.Period.Includes(full.End))
                Btn($"查看最近的账单  ·  {full.End:yyyy 年 M 月}",()=>ChangePeriod(Period.Month(full.End)),"link")
                    .Align(CenterX).Place(top:4).Into(empty);
            empty.Align(CenterX).At(table,0,1);
        }
        else
        {
            var list=new BillList(b=>BillLine(b,data,narrow,dates))
            {
                BorderThickness=Zero,Background=Brushes.Transparent,Padding=Zero,
                ItemsSource=filtered,SelectedItem=selected,SelectionMode=SelectionMode.Single
            };
            _billList=list;
            ScrollViewer.SetVerticalScrollBarVisibility(list,ScrollBarVisibility.Auto);
            ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Disabled);
            VirtualizingPanel.SetIsVirtualizing(list,true);
            VirtualizingPanel.SetVirtualizationMode(list,VirtualizationMode.Recycling);
            VirtualizingPanel.SetScrollUnit(list,ScrollUnit.Pixel);
            list.At(table,0,1);
            list.Loaded+=(_,_)=>{
                if(_billList!=list)return;
                if(Descendant<ScrollViewer>(list) is { } viewer)
                {
                    viewer.ScrollToVerticalOffset(_ledgerOffset);
                    viewer.ScrollChanged+=(_,_)=>{if(_billList==list)_ledgerOffset=viewer.VerticalOffset;};
                }
            };
            list.SelectionChanged+=(_,_)=>{
                if(_billList!=list || list.SelectedItem is not Bill entry)return;
                _vm.SelectedBill=entry.Id;
                Render();
            };
        }
        var footer=GridOf([-1,0]).Place(16,0,14,0).At(table,0,2);
        var loaded=_vm.Filters.Active?$"符合条件 {filtered.Count:N0} 笔  ·  共 {data.Bills.Count:N0} 笔":
            data.Complete?$"共 {data.Bills.Count:N0} 笔，已全部加载":$"已加载 {data.Bills.Count:N0} / {data.Stats.Overall.Count:N0} 笔";
        Txt(loaded,13,"Muted").At(footer);
        if(!data.Complete)
        {
            var more=Btn(_vm.Reading?"加载中…":"加载更多",()=>_=_vm.LoadAsync(true),"link","down",34).At(footer,1);
            more.IsEnabled=!_vm.Reading;
        }
        else Pill("只读","Muted","Subtle","lock").At(footer,1);
        Rule().Align(HorizontalAlignment.Stretch,TopY).At(table,0,2);
        if(selected!=null)BillDetail(selected,data.Meta).At(content,2);
        return outer;
    }
    private UIElement BillDetail(Bill item,LedgerMeta meta)
    {
        var content=GridOf(rows:[0,-1]);
        var head=GridOf([-1,0]).At(content);
        Txt("账单详情",16,"Ink",true).At(head);
        IconBtn("close","关闭详情",()=>{_vm.SelectedBill=null;Render();},"ghost",28).At(head,1);
        var fields=Stack().Place(top:10);
        var amount=Num(Money(item.Cents,P.Hidden,true,item.Income),24,item.Income?"AccentInk":"Ink",true);
        new Viewbox{Child=amount,StretchDirection=StretchDirection.DownOnly,HorizontalAlignment=LeftX,Height=37}.Into(fields);
        Rule().Place(top:12,bottom:3).Into(fields);
        void Field(string name,string value)
        {
            Txt(name,12,"Muted").Place(top:12).Into(fields);
            Txt(string.IsNullOrEmpty(value)?"—":value,14,"Ink",false,true).Place(top:4).Into(fields);
        }
        Field("账单日期",item.Day.ToString("yyyy 年 M 月 d 日"));
        Field("分类",(item.Income?"收入":"支出")+" · "+meta.CategoryName(item.Category,item.Kind));
        Field("标签",JoinedTags(item,meta));Field("备注",item.Note);
        Field("图片数量",$"{item.PhotoCount} 张");
        Scroll(fields).At(content,0,1);
        return Box(content,"Surface",14,17,"Line");
    }
}
