using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using System.Text.Json;
using static PanelForge.Ui;
namespace PanelForge;

public partial class Studio
{
    void Menu(string title, params (string, Action)[] actions)
    {
        var w = Dialog(this, title, 355, Math.Min(650, actions.Length * 46 + 84));
        var list = Col(); foreach (var (label, fn) in actions) list.Add(Btn(label, () => { w.Close(); fn(); }));
        w.Content = Box(Scroll(list)); w.ShowDialog();
    }
    bool Discard()
    {
        if (saved == p.Encode()) return true;
        var r = MessageBox.Show("保存当前工程的更改？", Title, MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        return r == MessageBoxResult.No || r == MessageBoxResult.Yes && Save();
    }
    void Reset(Project next, Workspace work, bool clean)
    {
        workspace.Dispose(); workspace = work; p = next; page = 0; undo.Clear(); redo.Clear(); views.Clear(); selection.Clear(); saved = clean ? p.Encode() : "";
        Rebuild(); Fit();
    }
    void New(Project model)
    {
        var dialog = Dialog(this, "新建工程 · Windows x64", 550, 480);
        var form = Fields.Form(model, model, (key, value) => typeof(Project).GetProperty(key)!.SetValue(model, value),
            ["Name", "Version", "Width", "Height"]);
        var path = Text("暂不选择，首次保存时指定目录", 13, Muted);
        string? target = null;
        void Browse()
        {
            var picker = new OpenFolderDialog { Title = "选择空目录或新建文件夹" };
            if (picker.ShowDialog(dialog) != true) return;
            if (Directory.EnumerateFileSystemEntries(picker.FolderName).Any())
                throw new IOException("请选择一个空目录");
            target = path.Text = picker.FolderName; path.ToolTip = target;
        }
        dialog.Content = Box(Docked(Scroll(Col(Text("应用与画布", 17, Ink, true), form, Text("工程目录", 15, Ink, true),
            Docked(path, right: Btn("选择目录", Browse)), Text("目标平台   Windows x64    ·    ZIP 独立运行包", 13, Muted))),
            bottom: Row(MainBtn("创建", () =>
            {
                if (model.Errors() is { Count: > 0 } errors) throw new InvalidDataException(string.Join("\n", errors));
                dialog.DialogResult = true;
            }), Btn("取消", dialog.Close))), White, 18);
        if (dialog.ShowDialog() != true || !Discard()) return;
        var work = new Workspace();
        try
        {
            if (target != null)
            {
                if (Directory.EnumerateFileSystemEntries(target).Any()) throw new IOException("所选目录已有内容");
                work.Open(target); work.Save(model);
            }
        }
        catch { work.Dispose(); throw; }
        Reset(model, work, target != null);
    }
    void Open(string? path = null, bool template = false)
    {
        if (path == null)
        {
            var f = new OpenFileDialog { Filter = "PanelForge 工程|project.json;draft.json;*.json;*.bak" }; if (f.ShowDialog() != true) return; path = f.FileName;
        }
        if (!Discard()) return;
        var draft = Path.Combine(Path.GetDirectoryName(path)!, "draft.json");
        if (File.GetLastWriteTimeUtc(draft) > File.GetLastWriteTimeUtc(path) &&
            Ask($"正式文件   {File.GetLastWriteTime(path):yyyy-MM-dd HH:mm:ss}\n较新草稿   {File.GetLastWriteTime(draft):yyyy-MM-dd HH:mm:ss}\n恢复草稿为新副本？")) path = draft;
        var next = Project.Decode(File.ReadAllText(path));
        next.AuthorizedDevices.Clear(); next.Simulation = true;
        if (next.Width is < 320 or > 8192 || next.Height is < 240 or > 8192 || next.Sheets.SelectMany(x => x.Items).Any(x => x.Width < 1 || x.Height < 1 || x.Width > 50000 || x.Height > 50000)) throw new InvalidDataException("画布或控件尺寸错误");
        var work = new Workspace();
        if (!template && Path.GetFileName(path) == "project.json" && Workspace.IsBundle(Path.GetDirectoryName(path)!))
        {
            if (!Ask("这是已发布的运行包。要以新工程副本打开并保留原包吗？")) return;
            template = true;
        }
        if (!template && Path.GetFileName(path) == "project.json") { if (workspace.Folder == Path.GetDirectoryName(path)) { p = next; page = 0; selection.Clear(); undo.Clear(); redo.Clear(); saved = p.Encode(); Rebuild(); Fit(); return; } work.Open(Path.GetDirectoryName(path)!); }
        else next.Id = Project.Key();
        Reset(next, work, work.Folder != null);
    }
    bool Save(bool copy = false)
    {
        if (workspace.Folder == null || copy || workspace.ReadOnly)
        {
            var dialog = new OpenFolderDialog { Title = "选择空目录保存工程，请先新建文件夹" };
            if (dialog.ShowDialog(this) != true) return false;
            if (Directory.EnumerateFileSystemEntries(dialog.FolderName).Any()) throw new IOException("请选择空目录，避免覆盖其他文件");
            var next = Project.Clone(p);
            if (copy || workspace.Folder != null) next.Id = Project.Key();
            var work = new Workspace();
            try { work.Open(dialog.FolderName); work.Save(next); }
            catch { work.Dispose(); throw; }
            workspace.Dispose(); workspace = work;
            p.Id = next.Id; undo.Clear(); redo.Clear();
        }
        else workspace.Save(p);
        saved = p.Encode(); State(); return true;
    }
    void ProjectMenu() => Menu("工程", ("新建空白工程", () => New(new() { Name = "新建工程" })), ("双设备试验台", () => New(Project.Demo())),
        ("打开工程", () => Open()), ("从模板创建", () => Open(null, true)), ("最近工程", () =>
        {
            if (!File.Exists(Workspace.Recent)) { MessageBox.Show("暂无工程"); return; }
            Menu("最近工程", File.ReadAllLines(Workspace.Recent).Select(f => (f, (Action)(() => Open(Path.Combine(f, "project.json"))))).ToArray());
        }
    ), ("恢复未保存草稿", () => Open(Path.Combine(Workspace.Settings, "unsaved.json"))), ("另存为", () => Save(true)), ("工程设置", Settings), ("载入界面组件", ImportGroup));
    void Settings()
    {
        var next = Project.Clone(p);
        if (Fields.Edit(this, p, next, "工程设置")) { Remember(); p = next; Rebuild(); Fit(); }
    }
    void Pages() => Menu("页面", ("新建页面", () => NewSheet(false)), ("复制页面", () => NewSheet(true)), ("重命名", () =>
    {
        if (Prompt(this, "页面名", Current.Name) is string s && s.Trim() != "") { Remember(); Current.Name = s; Rebuild(); }
    }
    ), ("设为首页", () => { Remember(); p.Home = Current.Id; Rebuild(); }
    ), ("上移", () => Shift(-1)), ("下移", () => Shift(1)), ("删除当前页", () =>
    {
        if (p.Sheets.Count < 2 || p.Home == Current.Id) throw new InvalidOperationException("至少保留一页，删除指定首页前请另设首页");
        var links = p.Sheets.Where(s => s != Current).SelectMany(s => s.Items
            .Where(w => w.Kind == Kind.按钮 && w.Action == ActionKind.跳转 && w.Target == Current.Id)
            .Select(w => s.Name + " / " + w.Title + " [" + w.Id + "]")).ToArray();
        if (links.Length != 0) throw new InvalidOperationException("请先调整以下导航按钮\n" + string.Join("\n", links));
        if (Ask("删除 " + Current.Name + "？")) { Remember(); p.Sheets.RemoveAt(page); page = 0; Rebuild(); }
    }
    ));
    void Shift(int sign)
    {
        int n = page + sign; if (n < 0 || n >= p.Sheets.Count) return; Remember(); (p.Sheets[page], p.Sheets[n]) = (p.Sheets[n], p.Sheets[page]); page = n; Rebuild();
    }
    void NewSheet(bool copy)
    {
        if (Prompt(this, "新页面名称", "页面 " + (p.Sheets.Count + 1)) is not string title) return;
        var s = copy ? Project.Clone(Current) : new Sheet();
        s.Name = title; s.Id = Project.Key(); foreach (var w in s.Items) { w.Id = Project.Key(); if (w.Target == Current.Id) w.Target = s.Id; }
        Remember(); p.Sheets.Add(s); Switch(p.Sheets.Count - 1);
    }
    void Duplicate() { if (Picked.Count > 0) Paste(Project.Clone(Picked)); }
    void Paste(List<Widget> list)
    {
        Remember(); selection.Clear();
        var groups = new Dictionary<string, string>();
        foreach (var w in list)
        {
            w.Id = Project.Key(); if (w.Group != "") { groups.TryAdd(w.Group, Project.Key()); w.Group = groups[w.Group]; }
            w.X = Math.Min(p.Width - w.Width, w.X + 16); w.Y = Math.Min(p.Height - w.Height, w.Y + 16); Current.Items.Add(w); selection.Add(w.Id);
        }
        Rebuild();
    }
    record Component(List<Widget> Items, List<Tag> Ports);
    void ExportGroup()
    {
        var dialog = new SaveFileDialog { Filter = "组件|*.pfcomponent" };
        if (dialog.ShowDialog() == true) File.WriteAllText(dialog.FileName, JsonSerializer.Serialize(new Component(Picked, p.Tags.Where(t => Picked.Any(w => w.Sources().Contains(t.Id))).ToList()), Project.Json));
    }
    void ImportGroup()
    {
        var f = new OpenFileDialog { Filter = "组件|*.pfcomponent" }; if (f.ShowDialog() != true) return;
        var c = JsonSerializer.Deserialize<Component>(File.ReadAllText(f.FileName), Project.Json)!;
        Dictionary<string, string> map = [];
        foreach (var port in c.Ports)
        {
            var matches = p.Tags.Where(t => t.Unit == port.Unit && (!port.Writable || t.Writable) && t.Type == port.Type).Select(t => t.Id).ToList();
            var id = Prompt(this, "映射 " + port.Id + " · 可用 " + string.Join(",", matches), matches.Contains(port.Id) ? port.Id : matches.FirstOrDefault() ?? "");
            if (id == null) return;
            if (!matches.Contains(id)) throw new InvalidDataException("数据类型、单位或权限不匹配");
            map[port.Id] = id;
        }
        foreach (var w in c.Items)
        {
            if (w.Sources().Any(x => !map.ContainsKey(x))) throw new InvalidDataException("组件有未声明的点位端口");
            w.Remap(map);
            if (w.Kind == Kind.按钮 && w.Action == ActionKind.跳转 && !p.Sheets.Any(s => s.Id == w.Target))
            {
                if (!Fields.Edit(this, p, w, "选择导航目标", ["Target"])) return;
            }
        }
        Paste(c.Items);
    }
    void Remove() { if (Picked.Count > 0) { Remember(); Current.Items.RemoveAll(w => selection.Contains(w.Id) && !w.Locked); Rebuild(); } }
    void Arrange()
    {
        var list = Picked.Where(w => !w.Locked).ToList(); if (list.Count == 0) return;
        void Change(Action fn) { Remember(); fn(); Rebuild(); }
        void Space(bool horizontal)
        {
            if (list.Count < 3) return;
            var sorted = list.OrderBy(w => horizontal ? w.X : w.Y).ToList();
            double begin = horizontal ? sorted[0].X : sorted[0].Y;
            double last = horizontal ? sorted[^1].X + sorted[^1].Width : sorted[^1].Y + sorted[^1].Height;
            double gap = (last - begin - list.Sum(w => horizontal ? w.Width : w.Height)) / (list.Count - 1);
            foreach (var w in sorted) { if (horizontal) w.X = begin; else w.Y = begin; begin += gap + (horizontal ? w.Width : w.Height); }
        }
        Menu("排列", ("组合", () => Change(() => { var id = Project.Key(); list.ForEach(w => w.Group = id); })), ("解组", () => Change(() => list.ForEach(w => w.Group = ""))),
            ("左对齐", () => Change(() => list.ForEach(w => w.X = list.Min(q => q.X)))), ("顶对齐", () => Change(() => list.ForEach(w => w.Y = list.Min(q => q.Y)))),
            ("水平等距", () => Change(() => Space(true))), ("垂直等距", () => Change(() => Space(false))),
            ("置顶", () => Change(() => { list.ForEach(w => Current.Items.Remove(w)); Current.Items.AddRange(list); })),
            ("置底", () => Change(() => { list.ForEach(w => Current.Items.Remove(w)); Current.Items.InsertRange(0, list); })));
    }
    void ValidateProject()
    {
        Report();
    }
    void Preview(bool sim)
    {
        var model = Project.Clone(p); model.Simulation = sim;
        new Runtime(model, true, Path.Combine(Session.Local(model), "preview")) { Owner = this }.ShowDialog();
    }
    async void Publish()
    {
        try
        {
            if (p.Errors().Count > 0) { ValidateProject(); return; }
            if ((workspace.Folder == null || saved != p.Encode()) && !Save()) return;
            var model = ReleaseOptions(); if (model == null) return;
            var f = new SaveFileDialog { Filter = "ZIP|*.zip", FileName = $"{model.Name}-{model.Version}-{(model.Simulation ? "sim" : "field")}.zip" };
            if (f.ShowDialog(this) != true) return;
            using var ct = new CancellationTokenSource();
            var dialog = Dialog(this, "发布", 430, 160);
            var status = Text("准备发布…");
            var progress = new Progress<string>(step => status.Text = step + "…");
            dialog.Content = Box(Col(status, Btn("取消", ct.Cancel)), White, 18);
            dialog.Closing += (_, _) => ct.Cancel();
            IsEnabled = false; dialog.Show();
            try
            {
                await Task.Run(() => Pack.Build(model, Path.Combine(AppContext.BaseDirectory, "runtime"), f.FileName, ct.Token, progress));
            }
            finally { IsEnabled = true; dialog.Close(); }
            ShowPackage(f.FileName, model.Simulation);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { MessageBox.Show(ex.Message, "发布失败", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }
}
