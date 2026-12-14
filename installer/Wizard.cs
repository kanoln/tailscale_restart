using System.Diagnostics;
using System.Security.Principal;
using Microsoft.Win32;

sealed class Wizard : Form
{
    static readonly Color Blue = Color.FromArgb(58, 79, 210);
    static readonly Color Ink = Color.FromArgb(20, 39, 73);
    static readonly Font Heading = new("Microsoft YaHei UI", 15, FontStyle.Bold);
    static readonly Font Body = new("Microsoft YaHei UI", 10);
    readonly Settings original = Deployment.Read();
    readonly InstallState plan = Deployment.State();
    readonly bool existing = File.Exists(Deployment.Config);
    readonly List<Target> targets = [];
    SystemService[] services = [];
    string? cli, address;
    bool busy, installed;
    int step;
    readonly Label title = TextLabel("", true), status = TextLabel("正在检测 Tailscale…"), path = TextLabel("");
    readonly Label message = TextLabel(""), result = TextLabel("");
    readonly TextBox name = new() { Width = 350, MaxLength = 64 }, user = new() { Width = 350 };
    readonly CheckBox automatic = Toggle("开机自动启动重连服务", true);
    readonly CheckBox recovery = Toggle("自动恢复 Tailscale");
    readonly CheckBox sameOwner = Toggle("允许同一 Tailscale 账号免密钥管理");
    readonly CheckBox unattended = Toggle("保存时开启 Tailscale 无人值守，退出 Windows 后仍保持组网");
    readonly CheckBox serve = Toggle("配置 Tailscale Serve");
    readonly NumericUpDown port = Number(1, 65535);
    readonly NumericUpDown check = Number(5,3600), retry = Number(0,10), delay = Number(1,120),
        stable = Number(0,3600), cooldown = Number(30,86400), keep = Number(1,3650);
    readonly ComboBox interval = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 90 };
    readonly CheckBox schedule = Toggle("定时检查"), fallback = Toggle("外网正常但无法验证组网时，允许定时或复网后重启 Tailscale");
    readonly FlowLayoutPanel[] pages = [Page(), Page(), Page(), Page()];
    readonly Button next = ButtonFor("下一步"), back = ButtonFor("上一步");
    readonly ListView list = new() { View = View.Details, CheckBoxes = true, FullRowSelect = true, MultiSelect = false,
        HideSelection = false, Width = 630, Height = 166, BorderStyle = BorderStyle.FixedSingle };
    readonly PictureBox qr = new() { Width = 300, Height = 300, SizeMode = PictureBoxSizeMode.Zoom };
    readonly TextBox url = new() { Width = 460, ReadOnly = true };
    readonly Button open = ButtonFor("打开管理页"), copy = ButtonFor("复制地址");

    static FlowLayoutPanel Page() => new() { AutoScroll = true, Dock = DockStyle.Fill,
        FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(25,12,10,12) };
    static Label TextLabel(string text, bool header = false) => new() { AutoSize = true, Text = text, UseMnemonic = false,
        ForeColor = header ? Ink : Color.FromArgb(70,86,111), Font = header ? Heading : Body,
        Margin = new Padding(4,7,4,7), MaximumSize = new Size(630,0) };
    static Button ButtonFor(string label) => new() { Text = label, AutoSize = true, MinimumSize = new Size(90,34),
        FlatStyle = FlatStyle.Flat, ForeColor = Blue, BackColor = Color.White, Cursor = Cursors.Hand };
    static NumericUpDown Number(int min, int max) => new() { Minimum = min, Maximum = max, Width = 90 };
    static CheckBox Toggle(string label, bool value = false) => new() { AutoSize = true, Checked = value,
        Text = label, Margin = new Padding(4,7,10,7) };
    static FlowLayoutPanel Row(params Control[] items)
    {
        var panel = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        panel.Controls.AddRange(items);
        return panel;
    }
    static Label Field(string label, int width = 135)
    {
        var text = TextLabel(label);
        text.MinimumSize = new Size(width,0);
        return text;
    }
    static void Style(Form form, string label, int width, int height)
    {
        form.Text = label;
        form.Font = Body;
        form.BackColor = Color.White;
        form.ForeColor = Ink;
        form.AutoScaleDimensions = new SizeF(96,96);
        form.AutoScaleMode = AutoScaleMode.Dpi;
        form.ClientSize = new Size(width,height);
        form.StartPosition = FormStartPosition.CenterScreen;
        form.MaximizeBox = false;
        form.FormBorderStyle = FormBorderStyle.FixedDialog;
    }

    public Wizard(bool showAddress, bool openWeb = false)
    {
        Style(this, "重连  ·  被控端配置", 710, 614);
        var top = new Panel { Dock = DockStyle.Top, Height = 65, BackColor = Color.FromArgb(240,244,255) };
        title.Location = new Point(28,16);
        top.Controls.Add(title);
        var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 65, FlowDirection = FlowDirection.RightToLeft,
            BackColor = top.BackColor, Padding = new Padding(10,10,25,0) };
        next.BackColor = Blue;
        next.ForeColor = Color.White;
        footer.Controls.AddRange([next,back,message]);
        message.MaximumSize = new Size(357,0);
        Controls.AddRange(pages);
        Controls.AddRange([top,footer]);

        var scan = ButtonFor("重新检测");
        var download = ButtonFor("下载 Tailscale");
        scan.Click += async (_,_) => await Guard(Detect);
        download.Click += (_,_) => Browse("https://tailscale.com/download/windows");
        name.Text = original.DeviceName;
        user.Text = plan.User ?? WindowsIdentity.GetCurrent().Name;
        pages[0].Controls.AddRange([
            TextLabel("本机环境", true), status, path, Row(scan,download), unattended,
            TextLabel("请先安装并登录 Tailscale。网络暂不可用时可先保存本地设置，联网后再配置入口。"),
            TextLabel("设备信息", true), Row(Field("设备显示名称"),name), Row(Field("桌面登录用户"),user),
            TextLabel("桌面程序会在这个用户登录后运行。仅管理系统服务时无需调整。")]);

        list.Columns.Add("管理对象",175);
        list.Columns.Add("重启方式",130);
        list.Columns.Add("Windows 服务 / 程序",300);
        list.ItemChecked += (_,e) => {
            if (e.Item.Index >= 0 && e.Item.Index < targets.Count)
                targets[e.Item.Index] = targets[e.Item.Index] with { Enabled = e.Item.Checked };
        };
        var add = ButtonFor("添加自定义程序");
        var edit = ButtonFor("编辑选中项");
        var remove = ButtonFor("移除");
        add.Click += (_,_) => Edit(true);
        edit.Click += (_,_) => Edit(false);
        remove.Click += (_,_) => {
            if (list.SelectedIndices.Count == 0) return;
            targets.RemoveAt(list.SelectedIndices[0]);
            RefreshList();
        };
        pages[1].Controls.AddRange([TextLabel("勾选允许手机和电脑管理的应用", true),
            TextLabel("多个同类服务时，请编辑并确认服务和程序路径。可全部取消勾选，仅守护组网。"),
            list, Row(edit,add,remove), TextLabel("组合模式会先关闭桌面客户端，再重启服务。未登录桌面时仅能恢复服务。")]);

        var network = original.Tailscale;
        var timing = network.ScheduledCheck;
        automatic.Checked = (int?)Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\Reconnect","Start",2) is null or 2;
        recovery.Checked = original.AutoRecovery;
        sameOwner.Checked = original.AllowServeManagement;
        serve.Checked = plan.Serve;
        port.Value = plan.Port;
        check.Value = network.CheckIntervalSeconds;
        keep.Value = original.Logging.RetentionDays;
        interval.Items.AddRange([1,2,3,4,6,8,12,24]);
        interval.SelectedItem = timing.IntervalHours;
        retry.Value = timing.RetryCount;
        delay.Value = timing.RetryIntervalSeconds;
        stable.Value = network.NetworkRecoveryDelaySeconds;
        cooldown.Value = network.RestartCooldownSeconds;
        schedule.Checked = timing.Enabled;
        fallback.Checked = timing.RestartIfUnverified;
        var advanced = ButtonFor("展开高级设置");
        var options = new FlowLayoutPanel { AutoSize = true, Visible = false, WrapContents = false, FlowDirection = FlowDirection.TopDown };
        options.Controls.AddRange([Row(Field("巡检间隔（秒）"),check,Field("日志保留（天）"),keep),
            Row(schedule,Field("间隔（小时）",105),interval),
            Row(Field("额外重试次数"),retry,Field("重试间隔（秒）"),delay),
            Row(Field("复网等待（秒）"),stable,Field("恢复冷却（秒）"),cooldown),fallback]);
        advanced.Click += (_,_) => {
            options.Visible = !options.Visible;
            advanced.Text = options.Visible ? "收起高级设置" : "展开高级设置";
        };
        pages[2].Controls.AddRange([Row(automatic,recovery),sameOwner,
            TextLabel("开启免密钥管理后，同一账号下能访问该端口的个人设备都可以操作。"),
            Row(serve,TextLabel("HTTPS 端口"),port),TextLabel("关闭或更换端口将移除本工具创建的旧入口，手动创建的规则会保留。"),
            advanced,options]);

        copy.Click += (_,_) => { if (address != null) { Clipboard.SetText(address); message.Text = "地址已复制"; } };
        open.Click += (_,_) => { if (address != null) Browse(address); };
        pages[3].Controls.AddRange([result, Row(url,copy,open),qr]);
        back.Click += (_,_) => { if (step == 3) Close(); else MoveTo(step - 1); };
        next.Click += async (_,_) => await Guard(async () => {
            if (step == 3) { busy = false; Close(); return; }
            if (cli == null) throw new InvalidOperationException("请先安装 Tailscale，然后重新检测。");
            if (string.IsNullOrWhiteSpace(name.Text)) throw new InvalidOperationException("请输入设备名称。");
            if (step == 1) VerifyTargets();
            if (step < 2) MoveTo(step + 1);
            else await Save();
        });
        MoveTo(showAddress ? 3 : 0);
        FormClosing += (_,e) => e.Cancel = busy;
        Shown += async (_,_) => await Guard(async () => {
            if (!showAddress) { await Detect(); return; }
            cli = Deployment.Cli(await Task.Run(Deployment.Services));
            if (cli == null) throw new InvalidOperationException("未检测到 Tailscale。");
            var route = await Deployment.Check(cli, plan.Port, original.Port);
            Finish(route.Url);
            if (openWeb && address != null) { Browse(address); busy = false; Close(); }
        });
    }

    void MoveTo(int index)
    {
        step = index;
        title.Text = new[] { "01    环境与设备", "02    选择管理对象", "03    守护与访问", "连接这台电脑" }[step];
        for (int i=0;i<pages.Length;i++) pages[i].Visible = i == step;
        next.Text = step == 3 ? "完成" : step == 2 ? "保存并启动服务" : "下一步";
        back.Visible = step is 1 or 2;
    }

    async Task Guard(Func<Task> action)
    {
        if (busy) return;
        busy = true;
        message.Text = "正在处理，请稍候…";
        UseWaitCursor = true;
        next.Enabled = back.Enabled = pages[step].Enabled = false;
        try { await action(); }
        catch (Exception ex)
        {
            var reason = installed ? "本地服务已启动，网络设置未完成。请检查 Tailscale 登录及 HTTPS 授权，联网后重新打开「配置管理」保存。\n\n" : "";
            MessageBox.Show(this, reason + ex.Message, "重连 · 请检查设置", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            if (installed) Finish(null);
        }
        finally
        {
            busy = false;
            if (!IsDisposed)
            {
                foreach (var page in pages) page.Enabled = true;
                next.Enabled = back.Enabled = true;
                UseWaitCursor = false;
                message.Text = "";
            }
        }
    }

    async Task Detect()
    {
        services = await Task.Run(Deployment.Services);
        cli = Deployment.Cli(services);
        if (cli == null)
        {
            status.Text = "没有找到 Tailscale 服务或命令行程序。";
            path.Text = "";
            return;
        }
        path.Text = cli;
        if (targets.Count == 0)
        {
            targets.AddRange(original.Targets);
            targets.AddRange(Deployment.Detect(services, original.Targets)
                .Select(t => existing ? t with { Enabled = false } : t));
            RefreshList();
        }
        try { status.Text = await Deployment.Probe(cli); }
        catch { status.Text = "已安装，暂时无法确认登录或连接状态。"; }
    }

    void RefreshList()
    {
        list.Items.Clear();
        foreach (var item in targets.ToArray())
            list.Items.Add(new ListViewItem([item.Name, item.Mode switch { "both"=>"服务 + 桌面","process"=>"仅桌面",_=>"仅服务" },
                item.Mode == "process" ? item.ExecutablePath : string.IsNullOrEmpty(item.ServiceName) ? "请编辑并选择服务" : item.ServiceName])
                { Checked = item.Enabled });
        if (targets.Count > 0) list.Items[0].Selected = true;
    }

    void Edit(bool add)
    {
        if (!add && list.SelectedIndices.Count == 0) return;
        int index = add ? -1 : list.SelectedIndices[0];
        var target = add ? new Target("app-" + Guid.NewGuid().ToString("N"),"",true,"service","","") : targets[index];
        using var dialog = new Form();
        Style(dialog,"管理对象",660,362);
        var view = Page();
        dialog.Controls.Add(view);
        var label = new TextBox { Width = 365, Text = target.Name };
        var mode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 175 };
        mode.Items.AddRange(["仅服务","仅桌面","服务 + 桌面"]);
        mode.SelectedIndex = target.Mode switch {"both"=>2,"process"=>1,_=>0};
        var service = new ComboBox { Width = 440, DropDownWidth = 660, AutoCompleteMode = AutoCompleteMode.SuggestAppend,
            AutoCompleteSource = AutoCompleteSource.ListItems };
        service.Items.AddRange(services.Where(s=>s.Name != "Tailscale").Cast<object>().ToArray());
        service.Text = target.ServiceName;
        var file = new TextBox { Width = 348, Text = target.ExecutablePath };
        var browse = ButtonFor("浏览");
        browse.Click += (_,_) => {
            using var picker = new OpenFileDialog { Filter = "应用程序 (*.exe)|*.exe" };
            if (picker.ShowDialog(dialog) == DialogResult.OK) file.Text = picker.FileName;
        };
        var wait = Number(0,30);
        wait.Value = target.RestartDelaySeconds;
        var save = ButtonFor("确定");
        var cancel = ButtonFor("取消");
        cancel.DialogResult = DialogResult.Cancel;
        save.Click += (_,_) => {
            if (string.IsNullOrWhiteSpace(label.Text)) { MessageBox.Show(dialog,"请输入显示名称。"); return; }
            var updated = target with { Name=label.Text.Trim(), Mode=new[]{"service","process","both"}[mode.SelectedIndex],
                ServiceName = (service.SelectedItem as SystemService)?.Name ?? service.Text.Trim(),
                ExecutablePath = file.Text.Trim().Trim('"'), RestartDelaySeconds = (int)wait.Value };
            if (add) targets.Add(updated); else targets[index] = updated;
            dialog.DialogResult = DialogResult.OK;
        };
        view.Controls.AddRange([Row(Field("显示名称"),label),Row(Field("重启方式"),mode), Row(Field("服务名称"),service),
            Row(Field("客户端路径"),file,browse),Row(Field("重启延迟（秒）"),wait),
            TextLabel("仅选择你信任的远控程序。服务名称可以输入关键词查找。"), Row(save,cancel)]);
        if (dialog.ShowDialog(this) == DialogResult.OK) RefreshList();
    }

    void VerifyTargets()
    {
        foreach (var target in targets.Where(t=>t.Enabled))
        {
            if (target.Mode != "process" && !services.Any(s=>s.Name.Equals(target.ServiceName,StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException($"{target.Name} 的服务无效，请编辑并选择有效服务。");
            if (target.Mode != "service" && (!File.Exists(target.ExecutablePath) || string.IsNullOrWhiteSpace(user.Text)))
                throw new InvalidOperationException($"{target.Name} 需要有效的客户端路径和桌面用户。");
        }
    }

    async Task Save()
    {
        var network = original.Tailscale;
        var settings = original with {
            DeviceName = name.Text.Trim(), AutoRecovery = recovery.Checked, AllowServeManagement = sameOwner.Checked,
            Logging = new((int)keep.Value), Targets = targets.ToArray(),
            Tailscale = network with {
                ExecutablePath = cli!, CheckIntervalSeconds = (int)check.Value,
                NetworkRecoveryDelaySeconds = (int)stable.Value, RestartCooldownSeconds = (int)cooldown.Value,
                ScheduledCheck = network.ScheduledCheck with { Enabled = schedule.Checked,
                    IntervalHours = (int)interval.SelectedItem!, RetryCount = (int)retry.Value,
                    RetryIntervalSeconds = (int)delay.Value, RestartIfUnverified = fallback.Checked }
            }
        };
        var options = plan with { Serve = serve.Checked, Port = (int)port.Value, User = user.Text.Trim() };
        message.Text = "正在检查端口并启动服务…";
        var link = await Deployment.Apply(settings,options,automatic.Checked,unattended.Checked,()=>installed=true);
        Finish(link);
    }

    void Finish(string? link)
    {
        MoveTo(3);
        result.Text = (installed ? "本地服务已启动。 " : "") + (link == null ? "没有确认管理地址。请在配置管理中检查 Serve 设置。" :
            "请用手机控制端扫码添加。二维码仅含地址。" + (sameOwner.Checked ? "" : " 另需本机 access.key。"));
        address = link;
        url.Text = link ?? "";
        copy.Enabled = open.Enabled = qr.Visible = link != null;
        if (link == null) return;
        using var stream = new MemoryStream(QRCoder.PngByteQRCodeHelper.GetQRCode(link, QRCoder.QRCodeGenerator.ECCLevel.Q, 8));
        using var image = Image.FromStream(stream);
        qr.Image = new Bitmap(image);
    }
    static void Browse(string link) => Process.Start(new ProcessStartInfo(link) { UseShellExecute = true });
}
