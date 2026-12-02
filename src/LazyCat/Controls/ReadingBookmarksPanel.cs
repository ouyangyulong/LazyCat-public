using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Avalonia.Media;
using LazyCat.Core;
using LazyCat.Services;

namespace LazyCat.Controls;

public class ReadingBookmarksPanel<TBookmark> : Grid where TBookmark:class,IReadingBookmark
{
    public ListBox List {get;}=new(){Name="TextBookmarksList",Focusable=true,Background=Brushes.Transparent,BorderThickness=new Thickness(0)};
    public TextBox RenameInput {get;}=new(){Name="TextBookmarkNameInput",Watermark="书签名称",MinWidth=0};
    private readonly Grid editor=new(){IsVisible=false,Margin=new Thickness(8,8,8,6)};
    private Guid? editing;
    private bool busy;
    private ResourceBudget.Reservation? retained;
    public Func<TBookmark,bool> CanDeleteWithKey {get;set;}=_=>true;
    private readonly Dictionary<Guid,(TBookmark Bookmark,int Ordinal)> byId=[];
    private IReadOnlyList<TBookmark> items=[];
    public IReadOnlyList<TBookmark> Items=>items;
    public Func<TBookmark,int?> PageNumber {get;set;}=_=>null;
    public Func<TBookmark,bool> PageUnavailable {get;set;}=_=>false;
    public event Action<string>? Notice;
    public event Action<TBookmark>? JumpRequested;
    public event Action<TBookmark,string>? RenameRequested;
    public event Action<TBookmark>? DeleteRequested;
    public ReadingBookmarksPanel()
    {
        List.Classes.Add("selection-list");
        RowDefinitions=new("Auto,*");
        editor.Children.Add(RenameInput);Children.Add(editor);Children.Add(List);Grid.SetRow(List,1);
        var rename=new MenuItem{Header="重命名"};var delete=new MenuItem{Header="删除"};
        var menu=new ContextMenu{ItemsSource=new[]{rename,delete}};
        List.ContextMenu=menu;
        menu.Opening+=(_,e)=>e.Cancel=busy||List.SelectedItem is not TBookmark;
        rename.Click+=(_,_)=>{menu.Close();BeginRename();};delete.Click+=(_,_)=>{menu.Close();DeleteSelected();};
        List.AddHandler(PointerPressedEvent,(_,e)=>
        {
            if(!busy&&e.GetCurrentPoint(List).Properties.IsRightButtonPressed)
                List.SelectedItem=BookmarkAt(e.Source);
        },RoutingStrategies.Tunnel,handledEventsToo:true);
        List.AddHandler(PointerReleasedEvent,(_,e)=>
        {
            if(e.InitialPressMouseButton!=MouseButton.Right)return;
            if(!busy){List.SelectedItem=BookmarkAt(e.Source);if(List.SelectedItem is TBookmark)menu.Open(List);}
            e.Handled=true;
        },RoutingStrategies.Tunnel,handledEventsToo:true);
        List.AddHandler(ContextRequestedEvent,(sender,e)=>
        {
            if(!busy&&List.SelectedItem is TBookmark&&!e.TryGetPosition(List,out _))menu.Open(List);
            e.Handled=true;
        },RoutingStrategies.Tunnel,handledEventsToo:true);
        // ListBoxItem consumes pointer release. Listen to the handled event too,
        // so the first click and repeated clicks on an already selected row jump.
        List.AddHandler(PointerReleasedEvent,(_,e)=>
        {
            if(!busy&&e.InitialPressMouseButton==MouseButton.Left&&BookmarkAt(e.Source) is { } bookmark)
            {List.SelectedItem=bookmark;JumpRequested?.Invoke(bookmark);e.Handled=true;}
        },RoutingStrategies.Bubble,handledEventsToo:true);
        List.ItemTemplate=new FuncDataTemplate<TBookmark>((bookmark,_)=>
        {
            if(bookmark is null)return null;
            var row=new Grid{ColumnDefinitions=new("*,Auto"),Margin=new Thickness(0,5),Background=Brushes.Transparent};
            var name=new TextBlock{Name="TextBookmarkTitle",Tag=bookmark,Text=GlyphSafeText.ForLayout(Title(bookmark)),TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center};
            var progress=new TextBlock{Name="TextBookmarkPageNumber",Tag=bookmark,Text=PageLabel(bookmark),Opacity=.65,Margin=new Thickness(6,0,2,0),VerticalAlignment=VerticalAlignment.Center};
            progress.Bind(TextBlock.FontSizeProperty,new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("LazyCatSmallUiFontSize"));
            row.Children.Add(name);row.Children.Add(progress);Grid.SetColumn(progress,1);
            return row;
        });
        List.SelectionChanged+=(_,_)=>{if(editing is not null)CancelRename();};
        KeyDown+=(_,e)=>
        {
            if(e.Source is TextBox)
            {
                if(e.Key==Key.Enter){CommitRename();e.Handled=true;}
                else if(e.Key==Key.Escape){CancelRename();e.Handled=true;}
                return;
            }
            if(busy)return;
            if(e.Key==Key.F2){BeginRename();e.Handled=true;}
            else if(e.Key==Key.Delete){if(List.SelectedItem is TBookmark selected&&CanDeleteWithKey(selected))DeleteSelected();e.Handled=true;}
            else if(e.Key==Key.Enter&&List.SelectedItem is TBookmark bookmark){JumpRequested?.Invoke(bookmark);e.Handled=true;}
        };
    }
    private string Title(TBookmark bookmark)
    {
        return $"{byId.GetValueOrDefault(bookmark.Id).Ordinal}、{bookmark.Name}";
    }
    private string PageLabel(TBookmark bookmark)=>PageUnavailable(bookmark)?"—":ReadingPageNumbers.Label(PageNumber(bookmark));
    public void RefreshPageNumbers()
    {
        foreach(var badge in List.GetVisualDescendants().OfType<TextBlock>())
            if(badge.Tag is TBookmark previous&&byId.TryGetValue(previous.Id,out var found))
            {
                var bookmark=found.Bookmark;
                if(badge.Name=="TextBookmarkPageNumber")badge.Text=PageLabel(bookmark);
                else if(badge.Name=="TextBookmarkTitle")badge.Text=GlyphSafeText.ForLayout(Title(bookmark));
            }
    }
    private static TBookmark? BookmarkAt(object? source)=>source is Visual visual
        ?visual.GetVisualAncestors().Prepend(visual).OfType<ListBoxItem>().FirstOrDefault()?.Content as TBookmark:null;
    public void Clear()
    {
        items=[];byId.Clear();List.ItemsSource=items;CancelRename();retained?.Dispose();retained=null;
    }
    public void SetItems(IReadOnlyList<TBookmark> bookmarks,Guid? selected=null)
    {
        var id=selected??(List.SelectedItem as TBookmark)?.Id;
        var next=ResourceBudget.Shared.Reserve("reading-bookmarks",checked(256L+bookmarks.Sum(b=>b.EstimatedBytes+128)));
        var previous=retained;retained=next;
        CancelRename();items=bookmarks;byId.Clear();for(var i=0;i<items.Count;i++)byId[items[i].Id]=(items[i],i+1);List.ItemsSource=items;previous?.Dispose();
        List.SelectedItem=items.FirstOrDefault(b=>b.Id==id);
    }
    public void SetBusy(bool value){busy=value;List.IsEnabled=editor.IsEnabled=!value;}
    public void SetNotice(string text)=>Notice?.Invoke(text);
    public void BeginRename()
    {
        if(busy||List.SelectedItem is not TBookmark bookmark)return;
        editing=bookmark.Id;RenameInput.Text=bookmark.Name;editor.IsVisible=true;RenameInput.Focus();RenameInput.SelectAll();
    }
    private void CommitRename()
    {
        if(busy||editing is not { } id||items.FirstOrDefault(b=>b.Id==id) is not { } bookmark)return;
        var name=(RenameInput.Text??"").Trim();
        if(name.Length==0){SetNotice("书签名称不能为空");RenameInput.Focus();return;}
        RenameRequested?.Invoke(bookmark,name);
    }
    public void CancelRename()
    {
        var restore=editor.IsVisible;editing=null;editor.IsVisible=false;
        if(restore&&!busy)List.Focus();
    }
    private void DeleteSelected(){if(!busy&&List.SelectedItem is TBookmark bookmark)DeleteRequested?.Invoke(bookmark);}
}
