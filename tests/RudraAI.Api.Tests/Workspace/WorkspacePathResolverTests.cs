using RudraAI.Api.Services;

namespace RudraAI.Api.Tests.Workspace;

public class WorkspacePathResolverTests
{
    [Theory]
    [InlineData("../secret.txt")]
    [InlineData("app-one/../../secret.txt")]
    [InlineData("app-one\\..\\..\\secret.txt")]
    [InlineData("/etc/passwd")]
    [InlineData("//server/share/x")]
    [InlineData("\\\\?\\C:\\x")]
    [InlineData("C:/Windows/x")]
    [InlineData("C:x")]
    [InlineData("app-one/notes.txt:hidden")]
    [InlineData("app-one/notes.txt::$DATA")]
    [InlineData("app-one/a\0b")]
    [InlineData("app-one/a\nb")]
    [InlineData("app-one/a|b")]
    [InlineData("app-one/<path>")]
    [InlineData("app-one/*.js")]
    [InlineData("app-one/.git./config")]
    [InlineData("app-one/.git /config")]
    [InlineData("app-one/NUL")]
    [InlineData("app-one/con.txt")]
    [InlineData("app-one/Aux/x.js")]
    [InlineData("app-one/com1.log")]
    [InlineData("app-one/GIT~1/config")]
    [InlineData("app-one/ENV~1.LOC")]
    public void Refuses_paths_that_leave_the_workspace_or_have_a_second_meaning(string path)
    {
        using var ws = new WorkspaceFixture();

        Assert.Equal(400, Assert.Throws<WorkspaceException>(() => ws.Paths.Normalize(path)).StatusCode);
        Assert.Equal(400, Assert.Throws<WorkspaceException>(() => ws.Paths.Resolve(path)).StatusCode);
        Assert.Equal(400, Assert.Throws<WorkspaceException>(() => ws.Paths.ResolveForWrite(path)).StatusCode);
    }

    [Theory]
    [InlineData("app-one/.git/config")]
    [InlineData("app-one/.GIT/hooks/pre-commit")]
    [InlineData("app-one\\Node_Modules\\x\\index.js")]
    [InlineData("app-one/.env")]
    [InlineData("app-one/.ENV.local")]
    [InlineData("app-one/.env/lib/site.py")]
    [InlineData("app-one/server.key")]
    [InlineData("app-one/id_ed25519")]
    [InlineData(".rudra/backups/x")]
    [InlineData("app-one/.rudra-0123.tmp")]
    public void Refuses_protected_paths_in_any_position_and_case(string path)
    {
        using var ws = new WorkspaceFixture();

        Assert.Equal(403, Assert.Throws<WorkspaceException>(() => ws.Paths.Normalize(path)).StatusCode);
    }

    [Theory]
    [InlineData("app-one/build/app.js", "build")]
    [InlineData("app-one/dist/app.js", "dist")]
    public void Says_which_part_of_the_path_is_protected(string path, string part)
    {
        using var ws = new WorkspaceFixture();

        var error = Assert.Throws<WorkspaceException>(() => ws.Paths.Normalize(path));
        Assert.Contains($"\"{part}\"", error.Message);
        Assert.Contains("different", error.Message);
    }

    [Theory]
    [InlineData("./app-one//src/app.js", "app-one/src/app.js")]
    [InlineData("`app-one\\src\\app.js`", "app-one/src/app.js")]
    [InlineData("app-one/[id]/(group)/_app.tsx", "app-one/[id]/(group)/_app.tsx")]
    [InlineData("app-one/.gitignore", "app-one/.gitignore")]
    [InlineData("app-one/console.log", "app-one/console.log")]
    [InlineData("app-one/builder/x", "app-one/builder/x")]
    [InlineData("app-one/my file~.txt", "app-one/my file~.txt")]
    [InlineData(".", "")]
    public void Accepts_normal_project_paths(string path, string expected)
    {
        using var ws = new WorkspaceFixture();

        Assert.Equal(expected, ws.Paths.Normalize(path));
    }

    [Fact]
    public void Refuses_a_path_too_long_for_the_change_log()
    {
        using var ws = new WorkspaceFixture();

        Assert.Throws<WorkspaceException>(() => ws.Paths.Normalize("app-one/" + string.Join('/', Enumerable.Repeat("folder", 80))));
    }

    [Fact]
    public async Task Never_goes_through_a_linked_folder()
    {
        using var ws = new WorkspaceFixture();
        File.WriteAllText(Path.Combine(ws.Outside, "mine.txt"), "private");
        ws.LinkFolderOutside("link");

        foreach (var path in new[] { "app-one/link", "app-one/link/mine.txt", "app-one/link/new/deep.txt" })
        {
            Assert.Equal(403, Assert.Throws<WorkspaceException>(() => ws.Paths.Resolve(path)).StatusCode);
            Assert.Equal(403, Assert.Throws<WorkspaceException>(() => ws.Paths.ResolveForWrite(path)).StatusCode);
        }

        await Assert.ThrowsAsync<WorkspaceException>(() => ws.SaveAsync("link/new/deep.txt", "x"));
        await Assert.ThrowsAsync<WorkspaceException>(() => ws.MoveAsync("link", "stolen"));
        Assert.Empty(ws.Files.List("app-one"));
        Assert.Empty(ws.Files.Search("app-one", "private"));
        Assert.DoesNotContain("link", ws.Files.BuildTreeSnapshot("app-one", 1_000));
        Assert.Equal(["mine.txt"], Directory.GetFileSystemEntries(ws.Outside).Select(Path.GetFileName));
    }

    [Fact]
    public void Refuses_a_link_whose_target_does_not_exist()
    {
        using var ws = new WorkspaceFixture();
        ws.LinkFolderOutside("link");
        Directory.Delete(ws.Outside, recursive: true);

        Assert.Equal(403, Assert.Throws<WorkspaceException>(() => ws.Paths.ResolveForWrite("app-one/link")).StatusCode);
        Assert.Equal(403, Assert.Throws<WorkspaceException>(() => ws.Paths.ResolveForWrite("app-one/link/a/b.txt")).StatusCode);
    }

    [Fact]
    public void Refuses_a_linked_file_as_a_write_target()
    {
        using var ws = new WorkspaceFixture();
        File.WriteAllText(Path.Combine(ws.Outside, "mine.txt"), "private");
        if (!ws.TryLinkFileOutside("notes.txt", "mine.txt"))
            return; // Windows without developer mode cannot create file links.

        Assert.Equal(403, Assert.Throws<WorkspaceException>(() => ws.Paths.ResolveForWrite("app-one/notes.txt")).StatusCode);
    }

    [Fact]
    public void Says_so_when_a_parent_is_a_file()
    {
        using var ws = new WorkspaceFixture();
        ws.Put("a.txt", "x");

        var error = Assert.Throws<WorkspaceException>(() => ws.Paths.ResolveForWrite("app-one/a.txt/b.txt"));
        Assert.Contains("a file, not a folder", error.Message);
    }
}
