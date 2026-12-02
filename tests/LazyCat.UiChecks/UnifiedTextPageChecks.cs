using System.Reflection;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private static void CheckUnifiedTextPages(string fixture)
    {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var file=Path.Combine(fixture,"unified-prefix.txt");
        var prose=Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("正文 中文 English 连续页码\n",400)));
        File.WriteAllBytes(file,new byte[]{0xff}.Concat(prose).ToArray());
        var view=new TextReaderView{TurnAnimationEnabled=false};using var host=new TestWindow(view);host.Window.Width=2000;host.Window.Height=700;Layout(host.Window,2000,700);
        view.Surface.EnablePageNumbers();var surface=view.Surface;
        void Ready()=>WaitUntil(()=>surface.TotalPages is not null&&!surface.IsLoading,60000);
        string? Label()
        {
            var spread=typeof(TextReadingSurface).GetField("pagedSpread",flags)!.GetValue(surface)!;
            return (string?)typeof(TextReadingSurface).GetMethod("PaperPageNumber",flags)!.Invoke(surface,[spread.GetType().GetProperty("Left")!.GetValue(spread)]);
        }
        var opening=TextDocument.OpenAsync(file,"utf-8",default);Pump(opening);Pump(view.OpenAsync(opening.Result,false,0,default));Ready();
        Check(surface.CurrentPage==1&&Label()=="— 01 —"&&surface.Position==1,"The first page labels its real byte boundary after an omitted invalid prefix");
        var index=typeof(TextReadingSurface).GetField("pageIndex",flags)!.GetValue(surface);var pages=surface.TotalPages;
        var spec=typeof(TextReadingSurface).GetProperty("PageSpec",flags)!.GetValue(surface);
        view.SetWide(true);Layout(host.Window,2000,700);Ready();
        Console.WriteLine($"TXT grouping spec={spec} -> {typeof(TextReadingSurface).GetProperty("PageSpec",flags)!.GetValue(surface)} sameTable={ReferenceEquals(index,typeof(TextReadingSurface).GetField("pageIndex",flags)!.GetValue(surface))}");
        Check(Equals(spec,typeof(TextReadingSurface).GetProperty("PageSpec",flags)!.GetValue(surface))
            &&ReferenceEquals(index,typeof(TextReadingSurface).GetField("pageIndex",flags)!.GetValue(surface))&&surface.TotalPages==pages&&surface.RightPageText.Length>0,
            "Equal single-paper geometry reuses the complete page table when pairing two pages");
        view.SetWide(false);Layout(host.Window,2000,700);Ready();
        Check(ReferenceEquals(index,typeof(TextReadingSurface).GetField("pageIndex",flags)!.GetValue(surface))&&surface.RightPageText=="",
            "Returning to single page reuses the table and removes the companion body");
        view.TurnAnimationEnabled=true;var before=view.DisplayPageNumbers;var turn=view.TurnAsync(1);
        WaitUntil(()=>view.IsTurning&&surface.CurrentPage!=before.First);
        Check(view.DisplayPageNumbers==before,"The footer retains the displayed source page while the new body is prepared under animation");
        Pump(turn);Check(view.DisplayPageNumbers.First==surface.CurrentPage&&view.DisplayPageNumbers.First!=before.First,"Animation completion publishes the target footer range");
        var beforeRefusal=surface.CurrentPage;
        using(var refusal=ResourceBudget.Shared.Reserve("check-snapshot-refusal",Math.Max(0,ResourceBudget.Shared.Limit-ResourceBudget.Shared.Used-(800L<<10))))
            Pump(view.TurnAsync(1));
        Check(surface.CurrentPage!=beforeRefusal&&view.DisplayPageNumbers.First==surface.CurrentPage,
            "Snapshot-budget fallback still commits the footer when no animation overlay was shown");
        File.AppendAllText(file,"追加内容");Pump(view.JumpToPageAsync(3));
        Check(surface.TotalPages is null&&surface.CurrentPage is null&&surface.PageCountError is not null&&Label() is null,
            "A confirmed source change invalidates paper numbers and the old navigation table together");
        view.Clear();var invalid=Path.Combine(fixture,"unified-invalid-only.txt");File.WriteAllBytes(invalid,[0xff,0xe2,0x82]);
        opening=TextDocument.OpenAsync(invalid,"utf-8",default);Pump(opening);Pump(view.OpenAsync(opening.Result,false,0,default));Ready();
        Check(surface.TotalPages==0&&surface.CurrentPage is null&&Label() is null,"A source containing only omitted invalid bytes has zero readable pages");
        view.Clear();
        var shared=Path.Combine(fixture,"shared-page-bookmarks.txt");File.WriteAllBytes(shared,prose);
        var store=new TextBookmarksStore(null);opening=TextDocument.OpenAsync(shared,"utf-8",default);Pump(opening);
        var sample=opening.Result.ReadPageWindowAsync(0,1024,false,default);Pump(sample);
        var firstAnchor=opening.Result.CaptureBookmarkAsync(sample.Result.ByteAt(4));Pump(firstAnchor);
        var secondAnchor=opening.Result.CaptureBookmarkAsync(sample.Result.ByteAt(12));Pump(secondAnchor);
        var add1=store.AddAsync(shared,firstAnchor.Result!);Pump(add1);var add2=store.AddAsync(shared,secondAnchor.Result!);Pump(add2);opening.Result.Dispose();
        var main=new MainWindow(new RecentFilesStore(Path.Combine(fixture,"multi-recent.json")),locationProvider:()=>[],textBookmarks:store)
            {Width=1500,Height=900,Opacity=0,ShowInTaskbar=false,Position=new PixelPoint(-20000,-20000)};
        main.Show();
        try
        {
            Pump((Task)typeof(MainWindow).GetMethod("OpenFilePath",flags)!.Invoke(main,[shared])!);
            var reader=main.FindControl<TextReaderView>("TextView")!;var button=main.FindControl<Button>("TextBookmarkButton")!;
            var panel=(TextBookmarksPanel)typeof(MainWindow).GetField("textBookmarksPanel",flags)!.GetValue(main)!;
            WaitUntil(()=>button.IsEnabled&&reader.Surface.TotalPages is >0&&panel.Items.Count==2,60000);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Pump(Task.Delay(100));
            Check(panel.Items.Count==2,"The TXT top button preserves multiple distinct anchors on the same page");
            panel.List.SelectedItem=panel.Items[0];var delete=new KeyEventArgs{RoutedEvent=InputElement.KeyDownEvent,Key=Key.Delete};panel.RaiseEvent(delete);Pump(Task.Delay(50));
            Check(delete.Handled&&panel.Items.Count==2,"A same-page multi-bookmark group cannot bypass contextual deletion through Delete");
            panel.List.ContextMenu!.Items.Cast<MenuItem>().Single(i=>i.Header as string=="删除").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            WaitUntil(()=>panel.Items.Count==1&&button.IsEnabled);
            Check(panel.Items[0].Id==add2.Result.Bookmark.Id,"Contextual TXT deletion removes only the selected independent bookmark");
        }
        finally{main.Close();}

    }
}
