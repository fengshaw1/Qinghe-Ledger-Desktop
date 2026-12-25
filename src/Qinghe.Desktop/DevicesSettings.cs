using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Qinghe.Core;
using static Qinghe.Desktop.Ui;

namespace Qinghe.Desktop;

internal sealed partial class MainWindow
{
    private UIElement DevicesPage()
    {
        var controls=Row(Btn("连接帮助",Help,"ghost","help").Place(right:10),Btn("添加手机",()=>_vm.Navigate(Screen.Pair),"primary","plus",40));
        var shell=PageShell(PageTitle("设备管理","仅当前选中的手机会被读取，授权可随时撤销。",controls));
        var items=Stack();
        var network=GridOf([-1,0],[0,0,0]);
        var title=Row(IconBox("wifi",_vm.Listening?"AccentInk":"Muted",_vm.Listening?"Mint":"Subtle",44),
            Stack(Txt(_vm.Listening?"局域网监听中":"局域网监听已关闭",17,"Ink",true),
                Txt(_vm.Listening?"等待已配对的手机主动连接。":"开启后，手机才能连接这台电脑。",13,"Muted").Place(top:4)).Place(left:13));
        title.At(network);
        var button=Btn(_vm.Listening?"关闭监听":"开启监听",()=>
        {
            if(_vm.Listening)
                Confirm("关闭监听？","所有手机将断开，电脑上的账单视图会被清空。下次需要手动开启监听。","关闭监听",()=>_=_vm.StopAsync(),true);
            else _=_vm.StartAsync(false);
        },_vm.Listening?"default":"primary","power").At(network,1);
        button.IsEnabled=!_vm.Connecting && (_vm.Listening || _vm.Adapter!=null);
        Rule().Place(top:18,bottom:18).At(network,0,1,2);
        var detail=GridOf([-1,24,-1]).At(network,0,2,2);
        var select=Stack().At(detail);
        Txt("当前网卡",13,"Muted").Place(bottom:8).Into(select);
        var row=GridOf([-1,0]).Into(select);
        NetworkSelector().At(row);
        IconBtn("refresh","重新检测网络",()=>_vm.RecheckNetwork(true)).Place(left:5).At(row,1);
        var info=InfoRows(true).At(detail,2);
        Box(network,"Surface",15,22,"Line").Place(top:18).Into(items);
        if(_vm.Adapter==null || _vm.NetworkWarning!=null)
            Txt(_vm.NetworkWarning??"未检测到可用网卡，请连接 Wi-Fi 或网线。",13,"Rose",false,true).Place(top:10).Into(items);
        if(_vm.PublicNetwork==true)
            Btn("Windows 将此网络标为公用，了解如何在可信网络上连接",Help,"ghost","info",32).Align(LeftX).Place(top:7).Into(items);
        int total=_vm.Devices.Count(x=>x.Active);
        Txt($"已配对的手机  ·  {total}",17,"Ink",true).Place(top:22,bottom:12).Into(items);
        if(total==0)
        {
            var empty=GridOf([-1,0]);
            Row(IconBox("phone","Muted","Subtle",44),Stack(Txt("还没有配对的手机",15,"Ink",true),
                Txt("用手机扫描配对二维码，核对编号后允许读取。",13,"Muted").Place(top:6)).Place(left:14)).At(empty);
            Btn("去配对",()=>_vm.Navigate(Screen.Pair),"soft","scan").At(empty,1);
            Box(empty,"Surface",14,24,"Line").Into(items);
        }
        foreach(var d in _vm.Devices.Where(x=>x.Active)) DeviceRow(d).Place(bottom:10).Into(items);
        var revoked=_vm.Devices.Where(x=>!x.Active).ToArray();
        if(revoked.Length>0)
        {
            Txt("已撤销的授权",16,"Muted",true).Place(top:13,bottom:12).Into(items);
            foreach(var old in revoked)DeviceRow(old).Place(bottom:9).Into(items);
        }
        Scroll(items).At(shell,0,1);
        return shell;
    }
    private Border DeviceRow(Device d)
    {
        bool selected=d.Id==P.DeviceId;
        bool online=_vm.Hub.Current(d.Id)!=null;
        var item=GridOf([0,-1,0]);
        IconBox("phone",selected?"AccentInk":"Muted",selected?"Mint":"Subtle",46).Place(right:15).At(item);
        var body=Stack().At(item,1);
        var id=Row().Into(body);
        var alias=Txt(d.Alias,16,d.Active?"Ink":"Muted",true).Into(id);
        alias.MaxWidth=_compact?135:270;alias.ToolTip=d.Alias;
        if(selected)Pill("当前手机").Place(left:10).Into(id);
        if(d.Active)
        {
            Pill(online?"在线":"离线",online?"AccentInk":"Muted",online?"SoftMint":"Subtle").Place(left:8).Into(id);
            IconBtn("edit","修改别名",()=>EditText("手机别名",d.Alias,32,
                text=>!string.IsNullOrWhiteSpace(text) && !text.Any(char.IsControl),
                name=>{ _vm.Repository.Rename(d.Id,name);_vm.ReloadDevices();Render();Toast("手机别名已更新。"); },
                "仅在这台电脑上显示。"),size:28).Place(left:5).Into(id);
        }
        string last=d.Active ? (d.LastSeen is { } seen?"上次连接  "+LocalTime(seen):"尚未建立正式会话") :
            "已撤销  "+LocalTime(d.RevokedAt!.Value);
        Txt(last+"    ·    "+d.ShortPin,12,"Muted",false,true).Place(top:6).Into(body);
        if(d.Active)
        {
            var ops=Row().At(item,2);
            if(!selected)Btn("切换",()=>_vm.SwitchDevice(d.Id),"soft").Place(right:8).Into(ops);
            Btn("撤销授权",()=>Confirm("撤销手机授权？",
                $"「{d.Alias}」的授权将立即失效。电脑会停止读取这部手机的账本，再次连接需要重新配对。",
                "确认撤销",()=>_=_vm.RevokeAsync(d.Id),true),"remove").Into(ops);
        }
        else Pill("已撤销","Muted","Subtle").At(item,2);
        return Box(item,"Surface",14,20,selected?"Focus":"Line");
    }
    private void EditText(string title,string value,int max,Func<string,bool> valid,Action<string> save,string hint)
    {
        var input=new TextBox{Text=value,MaxLength=max,Height=42}.Place(top:16);
        AutomationProperties.SetName(input,title);
        var buttons=GridOf([-1,12,-1]).Place(top:20);
        Btn("取消",CloseModal).At(buttons);
        var ok=Btn("保存",()=>{if(valid(input.Text)){CloseModal();save(input.Text);}},"primary").At(buttons,2);
        ok.IsEnabled=valid(value);
        input.TextChanged+=(_,_)=>ok.IsEnabled=valid(input.Text);
        input.KeyDown+=(_,e)=>{if(e.Key==Key.Enter && ok.IsEnabled){e.Handled=true;CloseModal();save(input.Text);}};
        Modal(title,Stack(input,Txt(hint,13,"Muted",false,true).Place(top:10),buttons));
        input.Focus();input.SelectAll();
    }
    private Button Toggle(string name,bool isOn,Action toggle)
    {
        var knob=Box(null,"White",9).Align(isOn?RightX:LeftX);
        knob.Width=knob.Height=18;
        var bg=Box(knob,isOn?"Primary":"Faint",13,3);
        bg.Width=43;bg.Height=24;
        var btn=Btn("",toggle,"ghost",height:30);
        btn.Content=bg;btn.Width=46;
        AutomationProperties.SetName(btn,name+(isOn?" 已开启":" 已关闭"));
        return btn;
    }
    private Grid Setting(string name,string desc,UIElement control)
    {
        var grid=GridOf([-1,0]).Place(0,15,0,15);
        Stack(Txt(name,15,"Ink",true),Txt(desc,13,"Muted",false,true).Place(top:5)).Place(right:20).At(grid);
        control.At(grid,1);
        return grid;
    }
    private void SettingGroup(StackPanel list,string title,params UIElement[] rows)
    {
        Txt(title,16,"Ink",true).Place(top:19,bottom:11).Into(list);
        var items=Stack();
        foreach(var row in rows)
        {
            if(items.Children.Count!=0)Rule().Into(items);
            row.Into(items);
        }
        var box=Box(items,"Surface",14,0,"Line").Into(list);
        box.Padding=new Thickness(21,3,21,3);
    }
    private UIElement SettingsPage()
    {
        var shell=PageShell(PageTitle("设置","自定义电脑显示、连接与隐私选项。"));
        var list=Stack();
        var startup=WindowsOptions.AutoStart;
        SettingGroup(list,"外观与隐私",
            Setting("深色模式","调整整个窗口的配色。",Toggle("深色模式",P.Dark,SwitchTheme)),
            Setting("隐藏金额","同时遮盖账单、详情和统计中的金额。",Toggle("隐藏金额",P.Hidden,()=>{P.Hidden=!P.Hidden;_vm.Save();Render();})),
            Setting("截屏保护","在受支持的 Windows 截图和共享工具中隐藏此窗口。",Toggle("截屏保护",P.ScreenPrivacy,()=>
                {P.ScreenPrivacy=!P.ScreenPrivacy;CapturePolicy();_vm.Save();Render();})));
        SettingGroup(list,"连接与启动",
            Setting("电脑名称",P.Name,Btn("修改",()=>EditText("电脑名称",P.Name,48,Protocol.ValidLabel,name=>
            {
                P.Name=name;_vm.Save();_vm.Hub.CancelInvitation();Render();Toast("已修改名称，下次邀请时生效。");
            },"可用汉字、英文字母、数字、空格和 . _ ( ) - ，首尾不含空格。"),"default","edit",34)),
            Setting("打开应用时开启监听","仅在上次确认的网卡和网络上启用，关闭应用后自动停止。",Toggle("自动开启监听",P.Resume,()=>
            {
                if(P.Resume){P.Resume=false;_vm.Save();Render();return;}
                if(_vm.Adapter is not { } adapter || _vm.Profile is not { } profile)
                {Toast("请连接 Windows 可识别的可信局域网后再开启。");return;}
                Confirm("在此网络自动监听？",$"请确认 {adapter.Label} 是可信的局域网。下次打开应用时，仅在同一网卡和网络上自动监听。","确认开启",()=>
                {
                    if(_vm.Adapter!=adapter || profile!=_vm.Profile){Toast("网络已变化，请重新确认。");return;}
                    P.RememberNetwork(adapter,profile);
                    P.Resume=true;_vm.Save();Render();
                });
            })),
            Setting("开机启动","登录 Windows 后自动启动青禾记账并最小化。",Toggle("开机启动",startup,()=>
            {
                if(_test)return;
                try{WindowsOptions.SetStart(!startup);Render();}
                catch(Exception){Toast("无法更改开机启动设置。");}
            })),
            Setting("专用网络防火墙规则","只允许本程序在专用网络接收本地子网的 TCP 48631 连接。需要管理员确认。",
                Row(Btn("移除",()=>Firewall(false),"ghost",height:34),Btn("添加规则",()=>Firewall(true),"default","shield",34).Place(left:5))));
        SettingGroup(list,"关于青禾记账",
            Setting("电脑版 1.0.0","适配 Android 1.1.0  ·  协议 v1  ·  仅局域网只读访问",Btn("连接帮助",Help,"ghost","help",34)),
            Setting("电脑完整指纹",_vm.Identity.HostPin,IconBox("lock","AccentInk","SoftMint",38)));
        Txt("仅在本机保存配对信息和偏好设置。关闭或断开后清空账单视图，不保存账单副本。",12,"Muted",false,true).Place(top:17,bottom:8).Into(list);
        Scroll(list).At(shell,0,1);
        return shell;
    }
    private void Firewall(bool add)
    {
        if(_test)return;
        Confirm(add?"添加专用网络规则？":"移除防火墙规则？",add?
            "将请求 Windows 管理员权限。规则限定当前程序、本地子网和专用网络，公用网络不生效。":
            "移除本程序添加的专用网络规则后，手机可能无法连接。",add?"添加规则":"移除",async()=>
            {
                try{Toast(await WindowsOptions.Firewall(add)?add?"已添加专用网络规则。":"已移除规则。":"未更改规则，请检查系统权限和现有规则。");}
                catch(Exception){Toast("未更改防火墙规则。");}
            });
    }
}
