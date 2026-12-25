using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Qinghe.Core;
using static Qinghe.Desktop.Ui;

namespace Qinghe.Desktop;

internal sealed partial class MainWindow
{
    private void UpdateClock()
    {
        _refreshHelp?.Invoke();
        if(_clockText!=null && _vm.Hub.Invitation is { } current)
        {
            int seconds=(int)Math.Clamp((current.ExpiresAt-Protocol.Now+999)/1000,0,120);
            _clockText.Text=$"{seconds/60:00}:{seconds%60:00}";
            _clockText.Foreground=B(seconds<20?"Orange":"AccentInk");
            if(_largeClock!=null){_largeClock.Text=_clockText.Text;_largeClock.Foreground=_clockText.Foreground;}
        }
        if(_progressText!=null && _vm.Reading)
            _progressText.Text=_vm.Progress>0 ? $"正在读取选定时段，已加载 {_vm.Progress} 笔…" : "正在读取手机账本…";
        if(_copySequence!=0 && DateTime.UtcNow-_lastCopied>=TimeSpan.FromSeconds(120))ClearClipboard();
    }
    private void CopyInvite()
    {
        if(_vm.Hub.ShareableInvitation is not { } invite || invite.ExpiresAt<=Protocol.Now || _test)return;
        try
        {
            var data=new DataObject();
            data.SetText(invite.Code);
            data.SetData("CanIncludeInClipboardHistory",new MemoryStream(new byte[4]));
            data.SetData("CanUploadToCloudClipboard",new MemoryStream(new byte[4]));
            Clipboard.SetDataObject(data,true);
            _copySequence=GetClipboardSequenceNumber();_lastCopied=DateTime.UtcNow;
            Toast("配对码已复制。请在手机上选择「粘贴配对码」。");
        }
        catch(Exception) { Toast("剪贴板正被使用，请稍后重试。"); }
    }
    private void ClearClipboard()
    {
        try
        {
            if(_copySequence!=0 && GetClipboardSequenceNumber()==_copySequence)Clipboard.Clear();
        }
        catch(Exception) { }
        _copySequence=0;
    }
    private UIElement PairPage()
    {
        var actions=Row();
        if(_vm.HasDevices || _vm.Listening) Btn("设备管理",()=>_vm.Navigate(Screen.Devices),"ghost","devices").Place(right:8).Into(actions);
        Btn("连接帮助",Help,"default","help").Into(actions);
        var page=PageShell(PageTitle(_vm.HasDevices?"添加手机":"连接手机",
            "在同一局域网中配对，直接查看手机上的青禾账本。",actions));
        var cards=GridOf([-1.06,_compact?14:20,-1]).Place(top:_compact?14:22).At(page,0,1);
        var invite=_vm.Hub.ShareableInvitation;
        var frame=Box(null,"Surface",17,0,"Line").At(cards);
        frame.Padding=new Thickness(_compact?19:30,_compact?14:24,_compact?19:30,_compact?15:24);
        frame.Child=invite!=null ? InvitationPanel(invite) : IntroPanel();
        var steps=Box(HowToPair(invite!=null || _vm.Hub.AwaitingQuery),"Surface",17,0,"Line").At(cards,2);
        steps.Padding=new Thickness(_compact?20:30,_compact?17:27,_compact?20:30,_compact?16:26);
        return page;
    }
    private UIElement IntroPanel()
    {
        var panel=GridOf(rows:[-1,0,0,0,0,0]);
        var hero=GridOf(rows:[-1,0]).At(panel);
        var art=Art("PairArt");
        art.MaxHeight=_compact?151:207;
        art.Place(bottom:_compact?3:10).At(hero);
        bool waiting=_vm.Hub.AwaitingQuery;
        var label=waiting?"手机已断开配对连接":_vm.InviteExpired?"二维码已过期":_vm.Listening?"已开启局域网监听":"用手机扫码配对";
        var subtitle=waiting?"请在手机上点「查询原申请」，重新生成会使原申请失效。":
            _vm.InviteExpired?"生成新的邀请后，即可重新扫码。":_vm.Listening?"生成一次性二维码后，使用手机扫描。":"配对后，保持电脑监听即可重连。";
        var intro=Stack(Txt(label,_compact?18:21,"Ink",true).Align(CenterX),
            Txt(subtitle,_compact?12:13,"Muted",false,true).Align(CenterX).Place(top:6));
        if(waiting)
        {
            _clockText=Num("",16,"AccentInk",true,true).Align(CenterX).Place(top:6).Into(intro);
        }
        intro.Place(bottom:_compact?14:23).At(hero,0,1);
        var line=GridOf([-1,0]).At(panel,0,1);
        Txt("选择可信的局域网",13,"Ink",true).At(line);
        IconBtn("refresh","重新检测网络",()=>_vm.RecheckNetwork(true),"ghost",27).At(line,1);
        NetworkSelector().Place(top:6).At(panel,0,2);
        InfoRows().Place(top:_compact?8:14,bottom:_compact?8:14).At(panel,0,3);
        string? warning=_vm.NetworkWarning;
        if(_vm.Adapter==null)warning="未检测到可用的局域网，请连接 Wi-Fi 或网线。";
        if(warning!=null) Txt(warning,12,"Rose",false,true).Place(bottom:8).At(panel,0,4);
        var start=Btn(_vm.Connecting?"正在准备…":waiting?"重新生成二维码":_vm.Listening?"生成配对二维码":"开启监听并生成二维码",()=>
        {
            if(_vm.Listening)_vm.Generate();
            else _=_vm.StartAsync(true);
        },"primary","scan",_compact?40:46).At(panel,0,5);
        start.IsEnabled=!_vm.Connecting && _vm.Adapter!=null;
        return panel;
    }
    private ComboBox NetworkSelector()
    {
        var opts=_vm.Networks;
        var c=Combo(opts.Count>0?opts.Select(n=>n.Label):["暂无可用网卡"],Math.Max(0,opts.ToList().FindIndex(n=>n==_vm.Adapter)),_vm.ChooseNetwork,"局域网网卡");
        c.IsEnabled=!_vm.Listening && !_vm.Connecting && opts.Count>0;
        c.Height=_compact?37:42;
        return c;
    }
    private Grid InfoRows(bool withAddress=false)
    {
        var data=GridOf([0,-1],withAddress?[0,0,0]:[0,0]);
        int n=0;
        void Fill(string key,string value,bool mono=false)
        {
            Txt(key,13,"Muted").Place(0,_compact?3:6,12,_compact?3:6).At(data,0,n);
            var v=mono?Num(value,_compact?13:14,"Ink",true,true):Txt(value,13,"Ink",true);
            v.TextAlignment=TextAlignment.Right;v.ToolTip=value;
            v.At(data,1,n++);
        }
        Fill("电脑名称",P.Name);
        if(withAddress)Fill("连接地址",_vm.Server.Network?.Endpoint??_vm.Adapter?.Endpoint??"—",true);
        Fill("电脑指纹",_vm.Identity.ShortPin,true);
        return data;
    }
    private Image CodeImage(Invitation invite,double limit)
    {
        var image=new Image{Source=Qr(invite),Stretch=Stretch.Uniform,MaxHeight=limit,MaxWidth=limit,
            HorizontalAlignment=CenterX,VerticalAlignment=VerticalAlignment.Center};
        RenderOptions.SetBitmapScalingMode(image,BitmapScalingMode.NearestNeighbor);
        AutomationProperties.SetName(image,"青禾记账配对二维码");
        return image;
    }
    private UIElement InvitationPanel(Invitation invite)
    {
        var wrap=GridOf(rows:[0,-1,0,0,0]);
        var h=GridOf([-1,0]).At(wrap);
        Txt("扫描二维码",_compact?17:19,"Ink",true).At(h);
        _clockText=Num("02:00",16,"AccentInk",true,true);
        var time=Box(Row(Ico("clock","AccentInk",15).Place(right:6),_clockText),"Mint",8).At(h,1);
        time.Padding=new Thickness(10,5,10,5);
        var qr=GridOf().Place(top:_compact?5:12,bottom:6).At(wrap,0,1);
        var image=CodeImage(invite,322);
        var target=Box(image,"White",12,3,"Line").Align(CenterX).At(qr);
        target.Cursor=System.Windows.Input.Cursors.Hand;
        target.ToolTip="点击放大二维码";
        target.MouseLeftButtonUp+=(_,_)=>LargeCode(invite);
        IconBtn("expand","放大二维码",()=>LargeCode(invite),"ghost",30).Align(RightX,VerticalAlignment.Bottom).At(qr);
        Txt("二维码仅可使用一次，请勿转发。",12,"Muted").Align(CenterX).At(wrap,0,2);
        InfoRows(true).Place(top:_compact?9:16,bottom:_compact?9:16).At(wrap,0,3);
        var actions=GridOf([-1,12,-1]).At(wrap,0,4);
        Btn("复制配对码",CopyInvite,"primary","copy",_compact?38:43).At(actions);
        Btn("重新生成",_vm.Generate,"default","refresh",_compact?38:43).At(actions,2);
        return wrap;
    }
    private void LargeCode(Invitation invite)
    {
        if(_vm.Hub.ShareableInvitation!=invite || invite.ExpiresAt<=Protocol.Now)return;
        var code=CodeImage(invite,Math.Min(440,ActualHeight-202));
        var clock=Num("",16,"AccentInk",true,true);
        Modal("扫码配对",Stack(Box(code,"White",12,6).Align(CenterX).Place(top:16),
            Row(Txt("电脑指纹   "+invite.ShortPin,14,"Muted").Place(right:24),clock).Align(CenterX).Place(top:12)),530);
        _largeQr=true;_largeClock=clock;
        UpdateClock();
    }
    private UIElement HowToPair(bool withCode)
    {
        var panel=GridOf(rows:[0,-1,0]);
        var heading=GridOf([-1,0]).At(panel);
        Txt("配对步骤",_compact?18:20,"Ink",true).At(heading);
        Pill("只读访问","AccentInk","Mint","shield").At(heading,1);
        var steps=GridOf([35,-1],[-1,-1,-1,-1]).Place(top:_compact?15:27,bottom:_compact?8:15).At(panel,0,1);
        var items=new (string title,string desc)[]{
            ("连接同一网络","让手机和电脑连接同一个可信的 Wi-Fi 或有线局域网。"),
            ("打开手机上的青禾记账","进入「我的」→「连接电脑」，选择扫码或粘贴配对码。"),
            ("核对电脑信息","确认电脑名称、地址和指纹一致，在手机上申请配对。"),
            ("在电脑上批准","核对两端的申请编号，允许后请保持手机应用在前台。") };
        int active=withCode?1:0;
        for(int i=0;i<items.Length;i++)
        {
            if(i<3)new Border{Width=1.5,Background=B(i<active?"Focus":"Line"),HorizontalAlignment=LeftX}
                .Place(15,32,0,3).At(steps,0,i);
            var num=Box(i<active?Ico("check","AccentInk",17):Num((i+1).ToString(),15,i==active?"White":"AccentInk",true).Align(CenterX),
                i==active?"Primary":"Mint",16).Align(LeftX,TopY).At(steps,0,i);
            num.Width=num.Height=31;
            var line=Stack(Txt(items[i].title,_compact?14:16,"Ink",true),
                Txt(items[i].desc,_compact?12.5:14,"Muted",false,true).Place(top:_compact?4:7)).Place(10,3,0,3).At(steps,1,i);
            ((TextBlock)line.Children[1]).LineHeight=_compact?19:22;
        }
        var privacy=GridOf([24,-1]);
        Ico("lock","AccentInk",18).Align(LeftX,TopY).Place(top:2).At(privacy);
        var explanation=Stack(Txt("账本只保存在手机上",14,"AccentInk",true),Txt(
            "电脑可读取账单和备注，图片仅显示数量。断开连接后清空电脑视图。",_compact?12:13,"Muted",false,true).Place(top:5)).At(privacy,1);
        ((TextBlock)explanation.Children[1]).LineHeight=_compact?18:21;
        var foot=Stack().At(panel,0,2);
        if(_vm.PublicNetwork==true)
        {
            var notice=Btn("当前为公用网络，查看连接提示",Help,"ghost","info",30);
            notice.Content=Row(Ico("info","Orange",15),Txt("当前为公用网络，查看连接提示",12,"Orange").Place(left:6),Ico("right","Orange",13).Place(left:3));
            notice.Align(LeftX).Place(bottom:6).Into(foot);
        }
        Box(privacy,"SoftMint",12,_compact?12:17).Into(foot);
        return panel;
    }
    private void Approval(PendingRequest request)
    {
        var content=Stack();
        Txt("请与手机显示的申请编号逐位核对。",14,"Muted",false,true).Place(top:11).Into(content);
        Box(Stack(Txt("申请编号",13,"Muted").Align(CenterX),
            Num(request.Number,36,"AccentInk",true,true).Align(CenterX).Place(top:6)),"SoftMint",12,16).Place(top:14).Into(content);
        var info=GridOf([-1,0],[0,0]).Place(top:16).Into(content);
        Txt("手机公钥指纹",13,"Muted").At(info);
        Num(request.ShortPin,15,"Ink",true,true).Align(RightX).At(info,1);
        Txt("申请时间",13,"Muted").Place(top:10).At(info,0,1);
        Num(LocalTime(request.Created,"yyyy-MM-dd HH:mm:ss"),14,"Ink").Align(RightX).Place(top:10).At(info,1,1);
        Txt("手机别名",13,"Muted").Place(top:16).Into(content);
        var alias=new TextBox{Text="我的手机"+(_vm.HasDevices?" "+(_vm.Devices.Count+1):""),MaxLength=32}.Place(top:6).Into(content);
        AutomationProperties.SetName(alias,"手机别名");
        Txt("读取全部账单及备注，图片仅含数量。",14,"Ink",true,true).Place(top:15).Into(content);
        var check=new CheckBox{Content="我已核对手机和电脑上的申请编号一致",FontSize=14}.Place(top:17).Into(content);
        var actions=GridOf([-1,12,-1]).Place(top:20).Into(content);
        Btn("拒绝",()=>{ CloseModal();_vm.Approve(request.Request,null); }).At(actions);
        var yes=Btn("允许只读访问",()=>
        {
            if(check.IsChecked!=true || string.IsNullOrWhiteSpace(alias.Text))return;
            var name=alias.Text.Trim();CloseModal();_vm.Approve(request.Request,name);
        },"primary",height:41).At(actions,2);
        yes.IsEnabled=false;
        void Validate()=>yes.IsEnabled=check.IsChecked==true && !string.IsNullOrWhiteSpace(alias.Text) && !alias.Text.Any(char.IsControl);
        check.Checked+=(_,_)=>Validate();check.Unchecked+=(_,_)=>Validate();
        alias.TextChanged+=(_,_)=>Validate();
        Modal("收到配对申请",content,480,false);
        _dialogRequest=request.Request;
    }
    private static string StageHint(LinkStage stage)=>stage switch
    {
        LinkStage.Received=>"已收到加密连接，正在等待手机发起握手。",
        LinkStage.WaitingProof=>"已收到握手，正在等待手机完成身份验证。",
        LinkStage.Pending=>"已收到配对申请，请核对两端的申请编号。",
        LinkStage.Approved=>"配对已批准，等待手机开启只读会话。若手机未收到结果，请点「查询原申请」。",
        LinkStage.Refused=>"配对未通过，请在两端重新核对设备和授权状态。",
        LinkStage.Expired=>"邀请已过期或已失效，请生成新的配对二维码。",
        LinkStage.Unknown=>"未找到这次申请，请确认手机选择的是这台电脑。",
        LinkStage.AwaitingQuery=>"审批前手机断开。可在倒计时内点「查询原申请」。",
        LinkStage.WaitingReady=>"身份已验证，等待手机确认账本就绪。请保持手机应用在前台。",
        LinkStage.Ready=>"手机已就绪，可以只读查看账本。已配对多台手机时，请在「设备」切换。",
        LinkStage.Disconnected=>"连接已断开，请在手机上打开青禾记账并保持在前台。",
        LinkStage.Revoked=>"这部手机的授权已撤销，继续使用需重新扫码配对。",
        LinkStage.TimedOut=>"连接超时，请检查局域网并保持手机应用在前台。",
        LinkStage.StorageError=>"电脑设备库暂时不可用，请稍后用手机查询原申请。",
        _=>"未通过身份或消息格式校验。请核对电脑指纹和手机应用版本。"
    };
    private void Help()
    {
        var help=Stack();
        void Item(string title,string text)
        {
            Txt(title,15,"Ink",true).Place(top:18).Into(help);
            var desc=Txt(text,14,"Muted",false,true).Place(top:6).Into(help);desc.LineHeight=23;
        }
        var statusPanel=new Border().Place(top:13).Into(help);
        (NetworkChoice? Adapter,bool? Public,bool Listening,bool Busy,LinkStatus? Report)? previous=null;
        void UpdateStatus()
        {
            var report=_vm.Hub.LastConnection;
            var snapshot=(_vm.Adapter,_vm.PublicNetwork,_vm.Listening,_vm.PortBusy,report);
            if(previous==snapshot)return;
            previous=snapshot;
            if(_vm.Adapter is not { } adapter)
            {
                statusPanel.Child=Box(Txt("暂无可用网络，请连接可信 Wi-Fi 或网线，并确认电脑已获取局域网 IPv4 地址。",14,"Ink",false,true),"Peach",12,14);
                return;
            }
            string type=_vm.PublicNetwork switch{true=>"公用网络",false=>"专用或域网络",null=>"网络类型未知"};
            var status=_vm.Listening?"监听中":_vm.PortBusy?"端口被占用":"尚未监听";
            var grid=GridOf([-1,0]);
            Txt($"{adapter.Name}  ·  {type}",13,"Muted",false,true).At(grid);
            Row(Dot(_vm.PortBusy?"Rose":_vm.Listening?"Green":"Faint",6),
                Txt(status,13,_vm.PortBusy?"Rose":"AccentInk",true).Place(left:6)).At(grid,1);
            var live=Stack(grid,Num(adapter.Endpoint,16,"Ink",true,true).Place(top:7));
            var hint=!_vm.Listening?(_vm.PortBusy?"请先关闭其他程序在此地址的监听，回到连接页刷新网卡后重试。":
                "请在「设备」中选择可信网卡并开启监听。"):
                report==null?"尚未收到手机的加密连接。若已申请配对，请检查网络、地址和防火墙。":
                $"最近连接  {report.Time:HH:mm:ss}    {StageHint(report.Stage)}";
            var message=Txt(hint,13,"Ink",false,true).Place(top:8).Into(live);
            message.LineHeight=21;
            AutomationProperties.SetName(message,"连接进度");
            statusPanel.Child=Box(live,_vm.PortBusy?"Peach":"SoftMint",12,14);
        }
        UpdateStatus();
        Item("无法扫码或配对码过期","配对码有效期为 120 秒。请同步两端的系统时间，重新生成后扫码，也可在手机端粘贴配对码。");
        Item("手机连不上电脑","保持手机应用在前台。确认两端位于同一子网，避免使用访客 Wi-Fi、热点隔离、VPN 或代理。电脑地址变化后请重新扫码。");
        Item("Windows 防火墙","只在信任的网络上连接。若网络标为公用，可在 Windows 网络属性中将可信的家庭网络设为专用，再到本应用「设置」添加仅专用网络、本地子网的入站规则。无需关闭防火墙。");
        Item("审批后手机未收到结果","请在手机上选择「查询原申请」。如果已重新配对，可到「设备」撤销不再使用的旧授权。");
        Btn("知道了",CloseModal,"primary").Place(top:22).Into(help);
        Modal("连接帮助",help,510);
        _refreshHelp=UpdateStatus;
    }
    private UIElement OfflinePage()
    {
        var head=PageTitle(_vm.Page==Screen.Bills?"账单":"统计","仅在手机连接并授权后读取。");
        var shell=PageShell(head);
        var body=Stack().Align(CenterX);
        Art("PairArt",270,147).Place(bottom:18).Into(body);
        Txt(_vm.HasDevices?"手机当前离线":"先连接你的手机",21,"Ink",true).Align(CenterX).Into(body);
        var text=!_vm.HasDevices?"扫码配对后，即可在这里查看账单和统计。":_vm.Listening?"请打开手机上的青禾记账并保持在前台。":"请开启局域网监听，并保持手机上的青禾记账在前台。";
        Txt(text,14,"Muted").Align(CenterX).Place(top:10).Into(body);
        if(_vm.NetworkWarning is { } warning)Txt(warning,13,"Rose",false,true).Align(CenterX).Place(top:10).Into(body);
        var line=Row().Align(CenterX).Place(top:24).Into(body);
        if(_vm.HasDevices && !_vm.Listening && _vm.Adapter!=null)
            Btn("开启监听",()=>_=_vm.StartAsync(false),"primary","power",42).Place(right:12).Into(line);
        Btn(_vm.HasDevices?"管理设备":"连接手机",()=>_vm.Navigate(_vm.HasDevices?Screen.Devices:Screen.Pair),
            _vm.HasDevices && !_vm.Listening?"default":"primary","devices",42).Into(line);
        Btn("连接帮助",Help,"ghost").Place(left:12).Into(line);
        Box(body,"Surface",16,20,"Line").Place(top:20).At(shell,0,1);
        return shell;
    }
}
