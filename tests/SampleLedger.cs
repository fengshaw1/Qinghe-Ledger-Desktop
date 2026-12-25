using System.Text.Json;
using System.IO;
using Qinghe.Core;

namespace Qinghe.Tests;

internal sealed class SampleLedger : ILedgerSession
{
    public string DeviceId { get; } = "synthetic-phone";
    public LedgerVersion? Version { get; set; } = new("v1",1);
    public bool Online => Version!=null;
    public List<string> Reads { get; } = [];
    public bool Empty { get; set; }
    public DateOnly Month { get; set; } = new(2026,12,1);

    private static readonly string[] Cat = ["餐饮","交通","购物","娱乐","居家","学习","其他","工资","理财","其他"];
    private static readonly string[] Emojis = ["🍜","🚇","🛒","🎧","🏡","📖","🍃","💼","💰","🎁"];
    private static readonly string[] Names = ["日常","通勤","朋友","旅行","工作","阅读"];
    private static readonly string[] Notes = ["午餐 · 番茄牛肉面","地铁","超市采购","电影票","水电费","书店","鲜花","月薪","理财收益","报销"];
    private static readonly long[] Amounts = [2650,400,12880,5600,32600,4980,3500,852000,32850,9200];
    public object Reply(string method, JsonElement param)
    {
        Reads.Add(method);
        var categories=Cat.Select((name,i)=>new{ id="c"+i,name,emoji=Emojis[i],kind=i<7?"expense":"income",historical=false }).ToArray();
        var tags=Names.Select((name,i)=>new{id="t"+i,name,emoji=""}).ToArray();
        var rows=Enumerable.Range(0,Empty?0:63).Select(i=>{
            int c= i==2 ? 7 : i==26 ? 8 : i==50 ? 9 : i%7;
            return new { id="bill-"+i,kind=categories[c].kind,cents=Amounts[c]+(i%6)*100L,
                day=Month.AddDays(24-i*24/62).ToString("yyyy-MM-dd"), category=categories[c].id,
                note=i==62?"最后一笔 <交通>":Notes[c],tags=(i%3==0 ? new[]{"t0","t2"} : new[]{"t"+(i%6)}),
                photoCount=i%5==0?2:0,created_at=1798200000000L-i*60000, updated_at=1798200000000L-i*60000 };
        }).ToArray();
        if(method=="ledger.meta")
            return new { count=rows.Length,range=Empty?(object)new{}:new { start=rows[^1].day,end=rows[0].day },categories,tags };
        var selected=rows.Where(r=>string.CompareOrdinal(r.day,param.GetProperty("start").GetString())>=0 &&
            string.CompareOrdinal(r.day,param.GetProperty("end").GetString())<=0).ToList();
        if(method=="ledger.bills")
        {
            var offset=param.GetProperty("offset").GetInt32();
            return new { rows=selected.Skip(offset).Take(30).ToList(),next=selected.Count>offset+30 ? offset+30:-1 };
        }
        if(method!="ledger.stats") throw new InvalidDataException();
        return new {
            overall=new { income=selected.Where(r=>r.kind=="income").Sum(r=>r.cents),
                expense=selected.Where(r=>r.kind=="expense").Sum(r=>r.cents), n=selected.Count },
            categories=selected.GroupBy(r=>r.category).Select(g=>new { id=g.Key, n=g.Count(),
                expense=g.Where(r=>r.kind=="expense").Sum(r=>r.cents),income=g.Where(r=>r.kind=="income").Sum(r=>r.cents)}),
            tags=selected.SelectMany(r=>r.tags.Select(t=>new{t,r})).GroupBy(item=>item.t).Select(g=>new{id=g.Key, n=g.Count(),
                expense=g.Where(x=>x.r.kind=="expense").Sum(x=>x.r.cents),income=g.Where(x=>x.r.kind=="income").Sum(x=>x.r.cents)}),
            daily=selected.GroupBy(r=>r.day).Select(g=>new{day=g.Key, n=g.Count(),expenseCount=g.Count(r=>r.kind=="expense"),
                expense=g.Where(r=>r.kind=="expense").Sum(r=>r.cents), income=g.Where(r=>r.kind=="income").Sum(r=>r.cents)})
        };
    }
    public Task<JsonElement> ReadAsync(string method,object parameters,LedgerVersion version,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Task.FromResult(JsonSerializer.SerializeToElement(Reply(method,JsonSerializer.SerializeToElement(parameters))));
    }
}
