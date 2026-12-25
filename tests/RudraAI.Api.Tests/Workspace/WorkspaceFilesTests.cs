using System.Text;
using RudraAI.Api.Services;

namespace RudraAI.Api.Tests.Workspace;

public class WorkspaceFilesTests
{
    private static readonly byte[] Utf8Mark = [0xEF, 0xBB, 0xBF];
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0, 0, 0, 13, 0xFF, 0xD8];

    private static async Task<WorkspaceException> Refused(int status, Func<Task> action)
    {
        var error = await Assert.ThrowsAsync<WorkspaceException>(action);
        Assert.Equal(status, error.StatusCode);
        return error;
    }

    /* ------------------------------------------------------------ encodings */

    [Fact]
    public async Task An_edit_keeps_the_byte_order_mark_and_windows_line_endings()
    {
        using var ws = new WorkspaceFixture();
        ws.Put("a.ps1", [.. Utf8Mark, .. "Write-Host 'é'\r\nexit\r\n"u8]);

        // The model and the web editor both send plain \n and no mark.
        await ws.SaveAsync("a.ps1", "Write-Host 'ü'\nexit 1\n");

        Assert.Equal([.. Utf8Mark, .. "Write-Host 'ü'\r\nexit 1\r\n"u8], ws.Bytes("a.ps1"));
    }

    [Fact]
    public async Task A_utf16_file_stays_utf16()
    {
        using var ws = new WorkspaceFixture();
        ws.Put("a.txt", [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes("one\r\n")]);

        Assert.Equal("one\r\n", ws.Files.Read("app-one/a.txt").Content);
        await ws.SaveAsync("a.txt", "one\ntwo\n");
        await ws.AppendAsync("a.txt", "three\n");

        Assert.Equal([.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes("one\r\ntwo\r\nthree\r\n")], ws.Bytes("a.txt"));
    }

    [Fact]
    public async Task A_file_in_an_old_encoding_keeps_its_bytes()
    {
        using var ws = new WorkspaceFixture();
        ws.Put("a.txt", [(byte)'c', (byte)'a', (byte)'f', 0xE9, (byte)'\n']);

        await ws.AppendAsync("a.txt", "ok\n");
        Assert.Equal([(byte)'c', (byte)'a', (byte)'f', 0xE9, (byte)'\n', (byte)'o', (byte)'k', (byte)'\n'], ws.Bytes("a.txt"));

        await Refused(415, () => ws.AppendAsync("a.txt", "বাংলা\n"));
    }

    [Fact]
    public async Task Binary_files_are_never_edited()
    {
        using var ws = new WorkspaceFixture();
        ws.Put("logo.png", Png);

        await Refused(415, () => ws.Files.WriteAsync("app-one/logo.png", "text", null, "app-one", null, null, false, default));
        await Refused(415, () => ws.AppendAsync("logo.png", "text"));
        Assert.Equal(Png, ws.Bytes("logo.png"));
        Assert.Empty(ws.Log());
    }

    [Fact]
    public async Task Append_starts_on_a_new_line_and_leaves_the_first_part_alone()
    {
        using var ws = new WorkspaceFixture();
        ws.Put("a.js", "// first\nmixed\r\nno newline at the end");

        await ws.AppendAsync("a.js", "const x = 1;\n");

        Assert.Equal("// first\nmixed\r\nno newline at the end\nconst x = 1;\n", ws.Text("a.js"));
    }

    /* ----------------------------------------------- never lose content */

    [Fact]
    public async Task Append_keeps_all_of_a_file_longer_than_the_read_limit()
    {
        using var ws = new WorkspaceFixture(o => o.MaxReadChars = 10);
        ws.Put("long.txt", "0123456789ABCDEFGHIJ\n");

        await ws.AppendAsync("long.txt", "end\n");

        Assert.Equal("0123456789ABCDEFGHIJ\nend\n", ws.Text("long.txt"));
    }

    [Fact]
    public async Task Saving_a_file_that_was_only_partly_shown_is_refused()
    {
        using var ws = new WorkspaceFixture(o => o.MaxReadChars = 10);
        ws.Put("long.txt", "0123456789ABCDEFGHIJ\n");

        var opened = ws.Files.Read("app-one/long.txt");
        Assert.True(opened.Truncated);
        await Refused(413, () => ws.SaveAsync("long.txt", opened.Content + "!"));
        Assert.Equal("0123456789ABCDEFGHIJ\n", ws.Text("long.txt"));
    }

    [Fact]
    public async Task Text_that_could_not_be_opened_again_is_refused()
    {
        using var ws = new WorkspaceFixture(o => o.MaxReadChars = 10);
        ws.Put("a.txt", "short");

        await Refused(413, () => ws.SaveAsync("a.txt", "0123456789ABCDEF"));
        Assert.Equal("short", ws.Text("a.txt"));
    }

    [Fact]
    public async Task Creating_a_file_never_replaces_one_that_exists()
    {
        using var ws = new WorkspaceFixture();
        ws.Put("index.html", "<h1>mine</h1>");

        // "New file" in the web page sends empty content and no hash.
        await Refused(409, () => ws.Files.WriteAsync("app-one/index.html", "", null, "app-one", null, null, true, default));
        Assert.Equal("<h1>mine</h1>", ws.Text("index.html"));
    }

    [Fact]
    public async Task A_save_over_a_newer_version_is_a_conflict()
    {
        using var ws = new WorkspaceFixture();
        ws.Put("a.txt", "one");
        var opened = ws.Hash("a.txt");
        ws.Put("a.txt", "newer");

        await Refused(409, () => ws.Files.WriteAsync("app-one/a.txt", "two", opened, "app-one", null, null, true, default));
        Assert.Equal("newer", ws.Text("a.txt"));
    }

    [Fact]
    public async Task A_file_is_never_changed_without_a_record()
    {
        using var ws = new WorkspaceFixture();
        ws.Put("a.txt", "one");
        ws.Changes.BeforeSave = () => throw new InvalidOperationException("database is down");

        await Assert.ThrowsAsync<InvalidOperationException>(() => ws.SaveAsync("a.txt", "two"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => ws.SaveAsync("new.txt", "x"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => ws.AppendAsync("a.txt", "x"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => ws.DeleteAsync("a.txt"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => ws.MoveAsync("a.txt", "b.txt"));

        Assert.Equal("one", ws.Text("a.txt"));
        Assert.Equal(["a.txt"], ws.ProjectFiles());
    }

    [Fact]
    public async Task Stopping_a_run_during_a_write_leaves_the_old_file_and_no_leftovers()
    {
        using var ws = new WorkspaceFixture();
        ws.Put("a.txt", "one");
        using var stop = new CancellationTokenSource();
        ws.Changes.BeforeSave = stop.Cancel;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ws.SaveAsync("a.txt", "two", stop.Token));

        Assert.Equal("one", ws.Text("a.txt"));
        Assert.Equal(["a.txt"], ws.ProjectFiles());
    }

    [Fact]
    public async Task A_failed_move_leaves_no_record()
    {
        using var ws = new WorkspaceFixture();
        ws.Put("src/a.txt", "one");

        await Refused(400, () => ws.MoveAsync("src", "src/inner"));
        await Refused(409, () => ws.MoveAsync("src/a.txt", "src"));

        // The file disappears between the check and the move.
        ws.Changes.BeforeSave = () => File.Delete(ws.Absolute("src/a.txt"));
        await Assert.ThrowsAnyAsync<IOException>(() => ws.MoveAsync("src/a.txt", "b.txt"));

        Assert.Empty(ws.Log());
    }

    [Fact]
    public async Task An_edit_made_during_a_save_is_not_lost()
    {
        using var ws = new WorkspaceFixture();
        ws.Put("a.txt", "one");
        ws.Changes.BeforeSave = () => ws.Put("a.txt", "typed just now");

        await Refused(409, () => ws.SaveAsync("a.txt", "two"));

        Assert.Equal("typed just now", ws.Text("a.txt"));
        Assert.Empty(ws.Log());
        Assert.Equal(["a.txt"], ws.ProjectFiles());
    }

    [Fact]
    public async Task A_rename_can_change_only_the_case()
    {
        using var ws = new WorkspaceFixture();
        ws.Put("App.js", "x");

        await ws.MoveAsync("App.js", "app.js");

        Assert.Equal(["app.js"], ws.ProjectFiles());
    }

    /* -------------------------------------------------------------- undo */

    [Fact]
    public async Task Undo_restores_the_exact_bytes_of_an_update()
    {
        using var ws = new WorkspaceFixture();
        byte[] original = [.. Utf8Mark, .. "a\r\nb\nc"u8];
        ws.Put("a.txt", original);

        var change = await ws.SaveAsync("a.txt", "new");
        await ws.UndoAsync(change);

        Assert.Equal(original, ws.Bytes("a.txt"));
        Assert.True(ws.Log().Single(c => c.Id == change.Id).IsUndone);
        await Refused(409, () => ws.UndoAsync(change));
    }

    [Fact]
    public async Task Undo_restores_a_deleted_binary_file()
    {
        using var ws = new WorkspaceFixture();
        ws.Put("logo.png", Png);

        var change = await ws.DeleteAsync("logo.png");
        Assert.False(ws.Exists("logo.png"));
        await ws.UndoAsync(change);

        Assert.Equal(Png, ws.Bytes("logo.png"));
    }

    [Fact]
    public async Task Undo_of_a_delete_does_not_replace_a_new_file()
    {
        using var ws = new WorkspaceFixture();
        ws.Put("a.txt", "old");
        var change = await ws.DeleteAsync("a.txt");
        ws.Put("a.txt", "written since");

        await Refused(409, () => ws.UndoAsync(change));

        Assert.Equal("written since", ws.Text("a.txt"));
        Assert.False(ws.Log().Single(c => c.Id == change.Id).IsUndone);
    }

    [Fact]
    public async Task Undo_refuses_to_lose_newer_edits()
    {
        using var ws = new WorkspaceFixture();
        ws.Put("a.txt", "one");
        var update = await ws.SaveAsync("a.txt", "two");
        var create = await ws.SaveAsync("b.txt", "made");
        ws.Put("a.txt", "edited by hand");
        ws.Put("b.txt", "edited by hand");

        Assert.Contains("changed", (await Refused(409, () => ws.UndoAsync(update))).Message);
        await Refused(409, () => ws.UndoAsync(create));

        Assert.Equal("edited by hand", ws.Text("a.txt"));
        Assert.Equal("edited by hand", ws.Text("b.txt"));
    }

    [Fact]
    public async Task Undo_works_after_the_file_or_its_folder_was_renamed()
    {
        using var ws = new WorkspaceFixture();
        ws.Put("src/a.txt", "one");
        var update = await ws.SaveAsync("src/a.txt", "two");
        await ws.MoveAsync("src/a.txt", "src/b.txt");
        await ws.MoveAsync("src", "lib");

        await ws.UndoAsync(update);

        Assert.Equal("one", ws.Text("lib/b.txt"));
        Assert.Equal(["lib/b.txt"], ws.ProjectFiles());
    }

    [Fact]
    public async Task Undo_works_step_by_step_through_a_rename_and_a_delete()
    {
        using var ws = new WorkspaceFixture();
        var create = await ws.SaveAsync("a.txt", "one\n");
        var update = await ws.SaveAsync("a.txt", "two\n");
        var rename = await ws.MoveAsync("a.txt", "b.txt");
        var delete = await ws.DeleteAsync("b.txt");

        await Refused(409, () => ws.UndoAsync(update));
        await ws.UndoAsync(delete);
        Assert.Equal("two\n", ws.Text("b.txt"));
        await ws.UndoAsync(rename);
        await ws.UndoAsync(update);
        Assert.Equal("one\n", ws.Text("a.txt"));
        await ws.UndoAsync(create);
        Assert.Empty(ws.ProjectFiles());
    }

    [Fact]
    public async Task Undo_can_itself_be_undone()
    {
        using var ws = new WorkspaceFixture();
        ws.Put("a.txt", "one");
        var change = await ws.SaveAsync("a.txt", "two");

        var undo = await ws.UndoAsync(change);
        await ws.UndoAsync(undo);

        Assert.Equal("two", ws.Text("a.txt"));
    }

    /* ----------------------------------------------- listing and search */

    [Fact]
    public void Search_is_not_used_up_by_dependencies_and_skips_binary_files()
    {
        using var ws = new WorkspaceFixture();
        for (var i = 0; i < 2_100; i++)
            ws.Put($"node_modules/p{i / 100}/f{i}.js", "needle");
        ws.Put("src/app.js", "a\r\nconst needle = 1;\r\n");
        ws.Put("src/logo.png", [.. Png, .. "needle"u8]);
        ws.Put(".env", "needle");

        var hit = Assert.Single(ws.Files.Search("app-one", "NEEDLE"));

        Assert.Equal(("app-one/src/app.js", 2, "const needle = 1;"), (hit.Path, hit.Line, hit.Preview));
    }

    [Fact]
    public void Search_accepts_one_file_as_its_scope()
    {
        using var ws = new WorkspaceFixture();
        ws.Put("a.js", "needle");
        ws.Put("b.js", "needle");

        Assert.Equal("app-one/b.js", Assert.Single(ws.Files.Search("app-one", "needle", "b.js")).Path);
    }

    [Fact]
    public void The_tree_shows_full_paths_and_hides_protected_files()
    {
        using var ws = new WorkspaceFixture();
        Assert.Equal("", ws.Files.BuildTreeSnapshot("app-one", 1_000));

        ws.Put("src/ui/app.js", "x");
        ws.Put("index.html", "x");
        ws.Put(".git/config", "x");
        ws.Put("dist/app.js", "x");

        Assert.Equal("src/\nsrc/ui/\nsrc/ui/app.js\nindex.html", ws.Files.BuildTreeSnapshot("app-one", 1_000));
    }

    [Fact]
    public void A_cut_tree_ends_on_a_whole_name_and_says_so()
    {
        using var ws = new WorkspaceFixture();
        for (var i = 0; i < 50; i++)
            ws.Put($"file-{i:00}.txt", "x");

        var lines = ws.Files.BuildTreeSnapshot("app-one", 200).Split('\n');

        Assert.All(lines[..^1], line => Assert.Matches(@"^file-\d\d\.txt$", line));
        Assert.Contains("more", lines[^1]);
    }
}
