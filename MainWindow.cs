using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Avalonia.Media;
using Avalonia.Interactivity;

namespace BlockForge;
public sealed class MainWindow : Window
{
    readonly Settings settings;
    readonly ComboBox profiles=new(){MinWidth=280};
    readonly ComboBox categories=new(){MinWidth=150};
    readonly ListBox list=new(){MinHeight=240};
    readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap};
    readonly TextBox query=new(){Watermark="Search Modrinth"};
    readonly ListBox results=new(){MinHeight=140};
    readonly ListBox history=new(){MinHeight=100};
    readonly ListBox batches=new(){MinHeight=100};
    bool busy;
    Profile? Current=>profiles.SelectedItem as Profile;
    string? Category=>categories.SelectedItem as string;
    public MainWindow()
    {
        Title="BlockForge Manager • "+Updates.Current.ToString(3); Width=1100; Height=760; MinWidth=760; MinHeight=540;
        settings=Core.Load();
        var auto=new CheckBox{Content="Automatically check for app updates",IsChecked=settings.AutoCheck};
        auto.Click+=(_,_)=>Run(()=>{settings.AutoCheck=auto.IsChecked==true;Core.Save(settings);});
        profiles.SelectionChanged+=(_,_)=>RefreshCategories();
        categories.SelectionChanged+=(_,_)=>{results.ItemsSource=null;Refresh();};
        var menu=new Menu{ItemsSource=new[]{
            new MenuItem{Header="_File",ItemsSource=new[]{Item("Add profile",AddProfile),Item("Remove profile",RemoveProfile)}},
            new MenuItem{Header="_About",ItemsSource=new[]{Item("Check for updates",CheckUpdate),Item("Roll back application",RollbackApp),Item("About BlockForge",()=>Message("BlockForge Manager","Version "+Updates.Current+" • Independent Minecraft content manager"))}}
        }};
        var header=new TextBlock{Text="BLOCKFORGE  /  CONTENT MANAGER",FontSize=22,FontWeight=FontWeight.Bold,Foreground=Brushes.LightGreen};
        var installed=new StackPanel{Spacing=8,Children={new TextBlock{Text="Installed content",FontSize=18},Row(categories,Button("Import file",Import),Button("Enable / disable",()=>WithContent((p,c)=>Core.Toggle(p,c))),Button("Remove",RemoveContent)),Row(Button("Check / update all content",UpdateAll)),list}};
        var discover=new StackPanel{Spacing=8,Children={new TextBlock{Text="Discover • Modrinth",FontSize=18},query,Row(Button("Search",Search),Button("Install selected",InstallRemote)),results,new TextBlock{Text="Results are filtered by the selected Minecraft version and loader. Required dependencies are resolved conservatively. Review the plan before applying.",TextWrapping=TextWrapping.Wrap}}};
        var tabs=new TabControl{ItemsSource=new[]{
            new TabItem{Header="Installed",Content=installed},
            new TabItem{Header="Discover",Content=discover},
            new TabItem{Header="History / rollback",Content=new StackPanel{Spacing=8,Children={new TextBlock{Text="Content snapshots are saved before changes.",TextWrapping=TextWrapping.Wrap},batches,Button("Roll back selected transaction",RollbackBatch),history,Button("Restore selected snapshot",Restore)}}},
            new TabItem{Header="Settings",Content=new StackPanel{Spacing=8,Children={auto,Button("Check for app updates",CheckUpdate),Button("Restore previous app version",RollbackApp),new TextBlock{Text="Application update and rollback currently support the installed Windows executable.",TextWrapping=TextWrapping.Wrap}}}}
        }};
        var main=new StackPanel{Margin=new Thickness(20),Spacing=14,Children={header,Row(profiles,Button("Add profile",AddProfile),Button("Detect installations",Detect),Button("Refresh",()=>{Refresh();return Task.CompletedTask;})),tabs,status}};
        Content=new DockPanel{Children={menu,new ScrollViewer{Content=main}}}; DockPanel.SetDock(menu,Dock.Top);
        ReloadProfiles();
        Opened+=async (_,_)=>{if(settings.AutoCheck&&!Environment.GetCommandLineArgs().Contains("--skip-update-check"))await Guard(()=>CheckUpdate(false));};
    }
    static StackPanel Row(params Control[] controls)=>new StackPanel{Orientation=Orientation.Horizontal,Spacing=7}.WithChildren(controls);
    Button Button(string title,Func<Task> action)
    {
        var b=new Button{Content=title};b.Click+=async (_,_)=>await Guard(action);return b;
    }
    MenuItem Item(string title,Func<Task> action){var m=new MenuItem{Header=title};m.Click+=async (_,_)=>await Guard(action);return m;}
    async Task Guard(Func<Task> action)
    {
        if(busy)return;busy=true;
        try{await action();}catch(Exception ex){status.Text=ex.Message;}finally{busy=false;}
    }
    void Run(Action a){try{a();}catch(Exception ex){status.Text=ex.Message;}}
    void ReloadProfiles(Guid? selected=null)
    {
        profiles.ItemsSource=settings.Profiles.ToArray();
        profiles.SelectedItem=settings.Profiles.FirstOrDefault(x=>x.Id==selected)??settings.Profiles.FirstOrDefault();
        RefreshCategories();
    }
    void RefreshCategories()
    {
        categories.ItemsSource=Current is {} p?Core.Categories(p):Array.Empty<string>();categories.SelectedIndex=0;
        results.ItemsSource=null;Refresh();
    }
    void Refresh()
    {
        Run(()=>{
            if(Current is not {} p||Category is not {} c){list.ItemsSource=null;history.ItemsSource=null;batches.ItemsSource=null;return;}
            list.ItemsSource=Core.List(p,c).ToArray();history.ItemsSource=Core.HistoryList(p).ToArray();batches.ItemsSource=Transactions.List(p);
            status.Text=p.Root;
        });
    }
    async Task Message(string title,string text)
    {
        var close=new Button{Content="OK",HorizontalAlignment=HorizontalAlignment.Right};
        var w=new Window{Title=title,Width=470,SizeToContent=SizeToContent.Height,WindowStartupLocation=WindowStartupLocation.CenterOwner,Content=new StackPanel{Margin=new Thickness(18),Spacing=12,Children={new ScrollViewer{MaxHeight=440,Content=new TextBlock{Text=text,TextWrapping=TextWrapping.Wrap}},close}}};
        close.Click+=(_,_)=>w.Close();await w.ShowDialog(this);
    }
    async Task<bool> Confirm(string title,string text)
    {
        var yes=new Button{Content="Continue"};var no=new Button{Content="Cancel"};
        var w=new Window{Title=title,Width=480,SizeToContent=SizeToContent.Height,WindowStartupLocation=WindowStartupLocation.CenterOwner,Content=new StackPanel{Margin=new Thickness(18),Spacing=12,Children={new ScrollViewer{MaxHeight=440,Content=new TextBlock{Text=text,TextWrapping=TextWrapping.Wrap}},Row(yes,no)}}};
        yes.Click+=(_,_)=>w.Close(true);no.Click+=(_,_)=>w.Close(false);return await w.ShowDialog<bool>(this);
    }
    async Task AddProfile()=>await AddProfile(null);
    async Task AddProfile(string? detected)
    {
        var name=new TextBox{Watermark="Profile name"};
        var root=new TextBox{Watermark="Minecraft or server folder",Text=detected};
        var version=new TextBox{Watermark="Minecraft version (e.g. 1.21.1)"};
        var edition=new ComboBox{ItemsSource=new[]{"Java","Bedrock"},SelectedIndex=0};
        var loader=new ComboBox{ItemsSource=new[]{"vanilla","fabric","forge","neoforge","quilt","paper","spigot","bukkit","purpur","folia","velocity","bungeecord","bedrock","pocketmine","powernukkitx"},SelectedIndex=0};
        var browse=new Button{Content="Browse"};var save=new Button{Content="Save profile"};var cancel=new Button{Content="Cancel"};var error=new TextBlock{TextWrapping=TextWrapping.Wrap};
        var w=new Window{Title="Add Minecraft profile",Width=520,SizeToContent=SizeToContent.Height,WindowStartupLocation=WindowStartupLocation.CenterOwner,Content=new StackPanel{Margin=new Thickness(18),Spacing=10,Children={name,root,browse,version,new TextBlock{Text="Edition"},edition,new TextBlock{Text="Loader / server type"},loader,error,Row(save,cancel)}}};
        browse.Click+=async (_,_)=>{var folders=await w.StorageProvider.OpenFolderPickerAsync(new(){AllowMultiple=false});if(folders.Count>0)root.Text=folders[0].TryGetLocalPath();};
        save.Click+=(_,_)=>{
            try{
                if(string.IsNullOrWhiteSpace(name.Text)||string.IsNullOrWhiteSpace(root.Text)||string.IsNullOrWhiteSpace(version.Text))throw new IOException("Name, folder and version are required.");
                var path=Path.GetFullPath(root.Text);
                if(!Directory.Exists(path))throw new IOException("Select an existing game or server folder.");
                if(settings.Profiles.Any(p=>string.Equals(p.Root,path,OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal)))throw new IOException("Use a different game directory for each profile to avoid mixing incompatible content.");
                var p=new Profile(Guid.NewGuid(),name.Text.Trim(),path,version.Text.Trim(),(string)loader.SelectedItem!,(string)edition.SelectedItem!);
                settings.Profiles.Add(p);Core.Save(settings);w.Close(p);
            }catch(Exception ex){error.Text=ex.Message;}
        };
        cancel.Click+=(_,_)=>w.Close();var added=await w.ShowDialog<Profile?>(this);if(added!=null)ReloadProfiles(added.Id);
    }
    async Task Detect()
    {
        var paths=Core.Detect().Where(x=>!settings.Profiles.Any(p=>p.Root==x)).ToArray();
        if(paths.Length==0){await Message("Detection","No new standard Minecraft folders detected. Use Add profile to browse manually.");return;}
        foreach(var p in paths)if(await Confirm("Installation detected",p))await AddProfile(p);
    }
    async Task RemoveProfile()
    {
        if(Current is {} p&&await Confirm("Remove profile","Remove this profile from BlockForge? Game files are not deleted.")){settings.Profiles.Remove(p);Core.Save(settings);ReloadProfiles();}
    }
    async Task Import()
    {
        if(Current is not {} p||Category is not {} cat)return;
        var picked=await StorageProvider.OpenFilePickerAsync(new(){AllowMultiple=false,Title="Select a compatible JAR or ZIP"});
        if(picked.FirstOrDefault()?.TryGetLocalPath() is {} path){
            if(!await Confirm("Import content","Install "+Path.GetFileName(path)+"? Local archives are not compatibility- or malware-verified."))return;
            Core.Install(p,cat,path);Refresh();
        }
    }
    Task WithContent(Action<Profile,Content> action){if(Current is {} p&&list.SelectedItem is Content c){action(p,c);Refresh();}return Task.CompletedTask;}
    async Task RemoveContent(){if(list.SelectedItem is Content c&&await Confirm("Remove content","Back up and remove "+c.Name+"?"))await WithContent(Core.Remove);}
    async Task Restore(){if(Current is {} p&&history.SelectedItem is Snapshot s&&await Confirm("Restore snapshot","Restore the selected file's previous state?")){Core.Restore(p,s);Refresh();}}
    async Task Search()
    {
        if(Current is not {} p||Category is not {} cat)return;
        status.Text="Searching Modrinth…";results.ItemsSource=await Modrinth.Search(p,cat,query.Text??"");status.Text="Search complete.";
    }
    async Task InstallRemote()
    {
        if(Current is not {} p||Category is not {} cat||results.SelectedItem is not Project item)return;
        await ReviewPlan(p,await ContentPlanner.Plan(p,cat,item.Id));
    }
    async Task UpdateAll()
    {
        if(Current is not {} p)return;
        status.Text="Identifying installed content and checking compatible releases…";
        await ReviewPlan(p,await ContentPlanner.Plan(p));
    }
    async Task ReviewPlan(Profile p,UpdatePlan plan)
    {
        var changes=string.Join("\n",plan.Changes.Select(x=>x.ToString()));
        var notices=string.Join("\n",plan.Notices.Take(20));
        if(plan.Notices.Length>20)notices+="\nAdditional skipped items: "+(plan.Notices.Length-20);
        if(plan.Changes.Length==0){await Message("Content updates","No safe compatible updates found.\n"+notices);Refresh();return;}
        if(!await Confirm("Review content changes",changes+"\n\n"+notices+"\n\nStop Minecraft/server before continuing. All changed files will be backed up."))return;
        status.Text="Downloading and verifying content…";
        await ContentPlanner.Apply(p,plan);Refresh();status.Text="Content transaction completed.";
    }
    async Task RollbackBatch()
    {
        if(Current is {} p&&batches.SelectedItem is ChangeBatch batch&&await Confirm("Roll back transaction","Restore all changed files? Stop Minecraft/server first. Later edits will cause rollback to be refused.")){Transactions.Rollback(p,batch);Refresh();}
    }
    Task CheckUpdate()=>CheckUpdate(true);
    async Task CheckUpdate(bool interactive)
    {
        try{
            var update=await Updates.Check();
            if(update==null){if(interactive)await Message("Updates","No newer published stable version found.");return;}
            if(await Confirm("Update available","Version "+update.Version+" is available. Install and restart? A previous executable will be retained."))await Updates.Apply(update);
        }catch(Exception ex){if(interactive)throw;status.Text="Automatic update check: "+ex.Message;}
    }
    async Task RollbackApp(){if(await Confirm("Application rollback","Restore the retained previous application executable and restart?"))Updates.Rollback();}
}
static class PanelExtensions
{
    public static StackPanel WithChildren(this StackPanel panel,Control[] children){foreach(var child in children)panel.Children.Add(child);return panel;}
}
