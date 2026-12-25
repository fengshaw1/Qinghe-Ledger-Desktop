using System.Globalization;
using System.Text.Json;

namespace Qinghe.Core;

public readonly record struct Period(DateOnly Start, DateOnly End)
{
    public int Days => End.DayNumber - Start.DayNumber + 1;
    public static Period Month(DateOnly day)
        => new(new(day.Year,day.Month,1),new(day.Year,day.Month,DateTime.DaysInMonth(day.Year,day.Month)));
    public bool Includes(DateOnly day) => day >= Start && day <= End;
    public IEnumerable<Period> Chunks()
    {
        if (Days < 1) throw new ReadFailure("INVALID");
        for (var first = Start; ; first = first.AddDays(366))
        {
            var last = End.DayNumber-first.DayNumber < 366 ? End : first.AddDays(365);
            yield return new(first,last);
            if (last == End) break;
        }
    }
    public string From => Start.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
    public string To => End.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
    public string Label => this == Month(Start) ? $"{Start:yyyy 年 M 月}" :
        Start==End ? $"{Start:yyyy 年 M 月 d 日}" : $"{Start:yyyy.MM.dd} – {End:yyyy.MM.dd}";
}

public sealed record Category(string Id,string Kind,string Name,string Emoji,bool Historical);
public sealed record Tag(string Id,string Name,string Emoji);
public sealed record LedgerMeta(long Count,Period? Range,IReadOnlyList<Category> Categories,IReadOnlyList<Tag> Tags)
{
    public Category? Category(string id,string kind) => Categories.FirstOrDefault(x=>x.Id==id && x.Kind==kind);
    public string CategoryName(string id,string kind) => Category(id,kind)?.Name ?? "其他";
    public string TagName(string id) => Tags.FirstOrDefault(t=>t.Id==id)?.Name ?? "未命名标签";
}
public sealed record Bill(string Id,string Kind,long Cents,DateOnly Day,string Category,string Note,
    IReadOnlyList<string> Tags,int PhotoCount,long CreatedAt,long UpdatedAt)
{
    public bool Income => Kind=="income";
    public override string ToString() => "[只读账单]";
}
public readonly record struct Totals(long Income,long Expense,long Count,long ExpenseCount=0)
{
    public long Balance => Income - Expense;
    public static Totals operator +(Totals x,Totals y) => checked(new Totals(
        x.Income+y.Income,x.Expense+y.Expense,x.Count+y.Count,x.ExpenseCount+y.ExpenseCount));
    public static Totals For(IEnumerable<Bill> rows) => rows.Aggregate(new Totals(),(sum,b) =>
        sum+(b.Income?new Totals(b.Cents,0,1):new Totals(0,b.Cents,1,1)));
}

public sealed record LedgerStats(Totals Overall,IReadOnlyDictionary<(string Id,string Kind),Totals> Categories,
    IReadOnlyDictionary<string,Totals> Tags,IReadOnlyDictionary<DateOnly,Totals> Daily);
public sealed record LedgerSnapshot(string DeviceId,LedgerVersion Version,Period Period,LedgerMeta Meta,
    IReadOnlyList<Bill> Bills,int Next,LedgerStats Stats,DateTime ReadTime)
{
    public bool Complete => Next < 0;
    public override string ToString() => "[账本视图]";
}

public sealed record BillFilter(string? Kind=null,string? CategoryId=null,string? TagId=null,string? Search=null)
{
    public bool Active => Kind!=null || CategoryId!=null || TagId!=null || !string.IsNullOrWhiteSpace(Search);
    public IReadOnlyList<Bill> Apply(LedgerSnapshot view)
    {
        if (!Active) return view.Bills;
        if (!view.Complete) throw new InvalidOperationException("筛选前需要取齐选定时段。");
        return view.Bills.Where(x => (Kind==null || x.Kind==Kind) && (CategoryId==null || x.Category==CategoryId)
            && (TagId==null || x.Tags.Contains(TagId)) &&
            (string.IsNullOrWhiteSpace(Search) || x.Note.Contains(Search.Trim(),StringComparison.OrdinalIgnoreCase))).ToList();
    }
}

public sealed class ReadClient(ILedgerSession session)
{
    private static string Text(JsonElement elem, string key) =>
        elem.TryGetProperty(key,out var value) && value.ValueKind==JsonValueKind.String ? value.GetString()! : "";
    private static string Id(JsonElement item)
    {
        var result = item.ValueKind switch
        {
            JsonValueKind.String => item.GetString()!,
            JsonValueKind.Number => item.GetInt64().ToString(CultureInfo.InvariantCulture),
            _ => throw new ReadFailure("INVALID")
        };
        return result.Length is > 0 and <= 512 ? result : throw new ReadFailure("INVALID");
    }
    private static string Key(JsonElement elem) => Id(elem.GetProperty("id"));
    private static string Kind(JsonElement elem) => elem.Field("kind") switch
    {
        "expense" => "expense","income" => "income", _ => throw new ReadFailure("INVALID")
    };
    private static long Nonnegative(long n) => n>=0 ? n : throw new ReadFailure("INVALID");
    private static long Num(JsonElement elem,string name,long? fallback = null)
        => elem.TryGetProperty(name,out var value) && value.ValueKind != JsonValueKind.Null ?
            Nonnegative(value.GetInt64()) : fallback ?? throw new ReadFailure("INVALID");
    private static DateOnly Day(string value) =>
        DateOnly.ParseExact(value,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None);
    private static JsonElement.ArrayEnumerator ArrayOf(JsonElement elem,string key) => elem.GetProperty(key).EnumerateArray();

    internal static LedgerMeta ParseMeta(JsonElement data)
    {
        var categories = ArrayOf(data,"categories").Select(c=>new Category(Key(c),Kind(c),c.Field("name",4096),Text(c,"emoji"),
            c.TryGetProperty("historical",out var h) && (h.ValueKind == JsonValueKind.True ||
            h.ValueKind == JsonValueKind.Number && h.GetInt32()!=0))).ToArray();
        var tags = ArrayOf(data,"tags").Select(t=>new Tag(Key(t),t.Field("name",4096),Text(t,"emoji"))).ToArray();
        Period? range = null;
        if (data.TryGetProperty("range",out var r) && r.ValueKind==JsonValueKind.Object)
        {
            foreach (var (a,b) in new[]{("start","end"),("min","max"),("first","last"),("minDay","maxDay"),("from","to")})
            {
                if (Text(r,a).Length==10 && Text(r,b).Length==10)
                {
                    range = new(Day(Text(r,a)),Day(Text(r,b)));
                    if(range.Value.Days<1)throw new ReadFailure("INVALID");
                    break;
                }
            }
        }
        return new(Num(data,"count"),range,categories,tags);
    }

    private void Guard(LedgerVersion version,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!session.Online || session.Version != version) throw new ReadFailure("STALE");
    }
    private static bool Reversed(Bill previous,Bill current) =>
        previous.Day < current.Day || previous.Day==current.Day && previous.CreatedAt < current.CreatedAt;
    private static void CheckPageTotals(IReadOnlyList<Bill> bills, int next, Totals expected)
    {
        if(bills.Count>expected.Count || next==-1 && bills.Count!=expected.Count)
            throw new ReadFailure("INCONSISTENT");
        if(next!=-1)return;
        // Only compare once the requested interval is fully loaded. Count
        // each bill once regardless of the number of attached tags.
        Totals actual;
        try { actual=Totals.For(bills); }
        catch(OverflowException){throw new ReadFailure("INCONSISTENT");}
        if(actual.Income!=expected.Income || actual.Expense!=expected.Expense)
            throw new ReadFailure("INCONSISTENT");
    }
    private async Task<(IReadOnlyList<Bill> Rows,int Next)> Page(Period period,int offset,LedgerVersion version,CancellationToken token)
    {
        Guard(version,token);
        if (offset is <0 or >10_000_000) throw new ReadFailure("INVALID");
        var data = await session.ReadAsync("ledger.bills",new { start=period.From,end=period.To,offset },version,token)
            .ConfigureAwait(false);
        if(data.GetProperty("rows").GetArrayLength()>30)throw new ReadFailure("INVALID");
        var rows = ArrayOf(data,"rows").Select(r => new Bill(Key(r),Kind(r),Num(r,"cents"),Day(r.Field("day")),
            Id(r.GetProperty("category")),Text(r,"note"),ArrayOf(r,"tags").Select(Id).Distinct().ToArray(),
            checked((int)Num(r,"photoCount",0)),Num(r,"created_at",0),Num(r,"updated_at",0))).ToArray();
        var next = data.GetProperty("next").GetInt32();
        if (rows.Any(x=>!period.Includes(x.Day) || x.Cents==0) ||
            rows.Zip(rows.Skip(1),Reversed).Any(reverse=>reverse) ||
            rows.DistinctBy(x=>x.Id,StringComparer.Ordinal).Count()!=rows.Length ||
            next != -1 && (next<=offset || next!=offset+rows.Length || next>10_000_000))
            throw new ReadFailure("INVALID");
        Guard(version,token);
        return (rows,next);
    }

    private static Totals Summary(JsonElement e) =>
        new(Num(e,"income",0),Num(e,"expense",0),Num(e,"n",0),Num(e,"expenseCount",0));

    internal async Task<LedgerStats> Statistics(Period period,LedgerVersion version,CancellationToken token)
    {
        var sum = new Totals();
        var categories = new Dictionary<(string,string),Totals>();
        var tags = new Dictionary<string,Totals>();
        var daily = new SortedDictionary<DateOnly,Totals>();
        foreach (var part in period.Chunks())
        {
            Guard(version,token);
            var data = await session.ReadAsync("ledger.stats",new { start=part.From,end=part.To },version,token)
                .ConfigureAwait(false);
            sum += Summary(data.GetProperty("overall"));
            foreach (var group in ArrayOf(data,"categories"))
            {
                var total = Summary(group);
                var id = Key(group);
                foreach (var kind in new[]{"expense","income"})
                {
                    long value = kind=="income" ? total.Income : total.Expense;
                    if (value == 0) continue;
                    var key = (id,kind);
                    categories[key] = categories.GetValueOrDefault(key) +
                        (kind=="income" ? new Totals(value,0,total.Count) : new Totals(0,value,total.Count,total.ExpenseCount));
                }
            }
            foreach (var group in ArrayOf(data,"tags"))
            {
                var id = Key(group);
                tags[id] = tags.GetValueOrDefault(id) + Summary(group);
            }
            for (var i=0; i<part.Days; i++) daily.Add(part.Start.AddDays(i),default);
            var present=new HashSet<DateOnly>();
            foreach (var day in ArrayOf(data,"daily"))
            {
                var date = Day(day.Field("day"));
                if (!part.Includes(date) || !present.Add(date)) throw new ReadFailure("INVALID");
                daily[date] = Summary(day);
            }
        }
        Guard(version,token);
        return new(sum,categories,tags,daily);
    }

    public async Task<LedgerSnapshot> LoadAsync(Period period,CancellationToken token)
    {
        var version = session.Version ?? throw new OperationCanceledException();
        if (period.Days < 1) throw new ReadFailure("INVALID");
        var meta = ParseMeta(await session.ReadAsync("ledger.meta",new {},version,token).ConfigureAwait(false));
        Guard(version,token);
        var first = Page(period,0,version,token);
        var stats = Statistics(period,version,token);
        await Task.WhenAll(first,stats).ConfigureAwait(false);
        Guard(version,token);
        var (rows,next) = await first;
        var result=await stats;
        if(result.Overall.Count>meta.Count)throw new ReadFailure("INCONSISTENT");
        CheckPageTotals(rows,next,result.Overall);
        return new(session.DeviceId,version,period,meta,rows,next,result,DateTime.Now);
    }

    public async Task<LedgerSnapshot> MoreAsync(LedgerSnapshot old,bool toEnd,IProgress<int>? progress,CancellationToken token)
    {
        if (old.DeviceId != session.DeviceId) throw new ReadFailure("STALE");
        Guard(old.Version,token);
        if (old.Complete) return old;
        List<Bill> bills = [..old.Bills];
        var unique = bills.Select(b=>b.Id).ToHashSet(StringComparer.Ordinal);
        int next = old.Next;
        do
        {
            var page = await Page(old.Period,next,old.Version,token).ConfigureAwait(false);
            if (page.Rows.Any(row => !unique.Add(row.Id)) ||
                bills.Count!=0 && page.Rows.Count!=0 && Reversed(bills[^1],page.Rows[0]))
                throw new ReadFailure("INVALID");
            bills.AddRange(page.Rows);
            next = page.Next;
            CheckPageTotals(bills,next,old.Stats.Overall);
            progress?.Report(bills.Count);
        }
        while (toEnd && next>=0);
        Guard(old.Version,token);
        return old with { Bills=bills, Next=next, ReadTime=DateTime.Now };
    }
}
