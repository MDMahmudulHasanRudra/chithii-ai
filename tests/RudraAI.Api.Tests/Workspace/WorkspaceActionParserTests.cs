using RudraAI.Api.Services;

namespace RudraAI.Api.Tests.Workspace;

public class WorkspaceActionParserTests
{
    private static WorkspaceAction Read(string reply, bool complete = true)
    {
        var result = WorkspaceActionParser.Parse(reply, complete);
        Assert.True(result.Ok, result.Error);
        Assert.False(result.Cut);
        return result.Action!;
    }

    [Theory]
    [InlineData("ACTION: WRITE\nPATH: a.js\nCONTENT:\nx = 1;\n<<<END>>>")]
    [InlineData("action: write\npath: a.js\ncontent:\nx = 1;\n<<<end>>>")]
    [InlineData("ACTION: WRITE\r\nPATH: a.js\r\nCONTENT:\r\nx = 1;\r\n<<<END>>>\r\n")]
    [InlineData("WRITE\nPATH: a.js\nCONTENT:\nx = 1;\n<<<END>>>")]
    [InlineData("WRITE a.js\nCONTENT:\nx = 1;\n<<<END>>>")]
    [InlineData("**ACTION:** WRITE\n**PATH:** `a.js`\n**CONTENT:**\nx = 1;\n<<<END>>>")]
    [InlineData("Sure! Here is the file.\n\nACTION: WRITE\nPATH: ./a.js.\nCONTENT:\nx = 1;\n<<<END>>>\nHope this helps!")]
    [InlineData("```\nACTION: WRITE\nPATH: a.js\nCONTENT:\nx = 1;\n<<<END>>>\n```")]
    [InlineData("```text\nACTION: WRITE\nPATH: a.js\nCONTENT:\nx = 1;\n```")]
    [InlineData("ACTION: WRITE\nPATH: a.js\nCONTENT:\n```js\nx = 1;\n```\n<<<END>>>")]
    [InlineData("ACTION: WRITE\nPATH: a.js\nCONTENT:\n```js\nx = 1;\n```\nThis sets x.\n<<<END>>>")]
    [InlineData("ACTION: WRITE\nPATH: a.js\nCONTENT: ```js\nx = 1;\n<<<END>>>")]
    [InlineData("ACTION: WRITE\nPATH: a.js\n```js\nx = 1;\n```")]
    [InlineData("ACTION: WRITE\nPATH: a.js\nCONTENT:\nx = 1;<<<END>>>")]
    [InlineData("ACTION: WRITE\nPATH: a.js\nCONTENT:\nx = 1;\n<<END>>")]
    [InlineData("ACTION: WRITE\nPATH: a.js\nCONTENT:\nx = 1;\n\n")]
    [InlineData("<think>\nI could use\nACTION: DELETE\nPATH: b.js\n</think>\n\nACTION: WRITE\nPATH: a.js\nCONTENT:\nx = 1;\n<<<END>>>")]
    [InlineData("I could use\nACTION: DELETE\nPATH: b.js\n</think>\nACTION: WRITE\nPATH: a.js\nCONTENT:\nx = 1;\n<<<END>>>")]
    public void Understands_the_ways_small_models_send_a_file(string reply)
    {
        var action = Read(reply);

        Assert.Equal(WorkspaceActionKind.Write, action.Kind);
        Assert.Equal("a.js", action.Path);
        Assert.Equal("x = 1;\n", action.Content);
    }

    [Theory]
    [InlineData("README.md", "```bash\nnpm install\n```\n\nText\n\n```js\nrun();\n```\n")]
    [InlineData("README.md", "# Title\n\nACTION: DELETE\nPATH: a.js\n\n<think>\n</think>\n")]
    [InlineData("prompt.py", "TEXT = '''\nACTION: WRITE\nPATH: x\nCONTENT:\n```\ncode\n```\n'''\n")]
    [InlineData("a.txt", "PATH: other.txt\nCONTENT:\n  indented\n\n\n")]
    [InlineData("a.sh", "cat <<END\nhello\nEND\n")]
    [InlineData("empty.txt", "")]
    public void Keeps_content_that_looks_like_the_protocol(string path, string content)
    {
        var action = Read($"ACTION: WRITE\nPATH: {path}\nCONTENT:\n{content}<<<END>>>");

        Assert.Equal(path, action.Path);
        Assert.Equal(content, action.Content);
    }

    [Fact]
    public void Removes_a_fence_around_a_whole_markdown_file()
    {
        var action = Read("ACTION: WRITE\nPATH: README.md\nCONTENT:\n```markdown\n# T\n```bash\nls\n```\n```\n<<<END>>>");

        Assert.Equal("# T\n```bash\nls\n```\n", action.Content);
    }

    [Fact]
    public void A_reply_that_was_cut_off_is_marked_and_loses_its_half_line()
    {
        var result = WorkspaceActionParser.Parse("ACTION: WRITE\nPATH: a.js\nCONTENT:\n```js\nline 1\nline 2\nlin", complete: false);

        Assert.True(result.Cut);
        Assert.Equal("line 1\nline 2\n", result.Action!.Content);
    }

    [Theory]
    [InlineData("ACTION: DELETE\nPATH: src/app")]
    [InlineData("ACTION: WRITE\nPATH: src/app.js\nCONT")]
    [InlineData("<think>\nLet me think about")]
    [InlineData("ACTION: WRITE\nPATH: a")]
    public void A_reply_cut_off_too_early_is_not_used(string reply)
        => Assert.False(WorkspaceActionParser.Parse(reply, complete: false).Ok);

    [Fact]
    public void A_file_that_was_finished_just_before_the_limit_is_complete()
        => Assert.Equal("x\n", Read("ACTION: WRITE\nPATH: a.js\nCONTENT:\nx\n<<<END>>>", complete: false).Content);

    [Fact]
    public void Two_files_without_an_end_marker_are_not_mixed()
    {
        var result = WorkspaceActionParser.Parse(
            "ACTION: WRITE\nPATH: a.js\nCONTENT:\na\n\nACTION: WRITE\nPATH: b.js\nCONTENT:\nb\n");

        Assert.False(result.Ok);
        Assert.Contains("<<<END>>>", result.Error);
    }

    [Fact]
    public void Uses_only_the_first_action_and_says_there_was_more()
    {
        var result = WorkspaceActionParser.Parse("ACTION: READ\nPATH: a.js\n\nACTION: DELETE\nPATH: b.js");

        Assert.Equal((WorkspaceActionKind.Read, "a.js"), (result.Action!.Kind, result.Action.Path));
        Assert.True(result.HasMore);
        Assert.False(WorkspaceActionParser.Parse("ACTION: READ\nPATH: a.js").HasMore);
        Assert.True(WorkspaceActionParser.Parse(
            "ACTION: WRITE\nPATH: a\nCONTENT:\nx\n<<<END>>>\nACTION: WRITE\nPATH: b\nCONTENT:\ny\n<<<END>>>").HasMore);
    }

    [Theory]
    [InlineData("Delete the old file, then write a new one.")]
    [InlineData("Read the file first to see what it does.")]
    [InlineData("I will list the files.")]
    [InlineData("ACTION: EXPLODE\nPATH: a")]
    [InlineData("")]
    public void A_sentence_is_not_an_action(string reply) => Assert.False(WorkspaceActionParser.Parse(reply).Ok);

    [Theory]
    [InlineData("ACTION: DELETE\nPATH: ..", "..")]
    [InlineData("ACTION: DELETE\nPATH: src/..", "src/..")]
    [InlineData("ACTION: DELETE\nPATH: _app.tsx", "_app.tsx")]
    [InlineData("ACTION: DELETE\nPATH: __init__.py", "__init__.py")]
    public void Does_not_change_which_file_a_path_means(string reply, string path) => Assert.Equal(path, Read(reply).Path);

    [Fact]
    public void Reads_the_other_actions()
    {
        Assert.Equal(".", Read("ACTION: LIST").Path);
        Assert.Equal("src", Read("LIST src").Path);
        Assert.Equal("src/a.js", Read("ACTION: READ src/a.js").Path);
        var move = Read("ACTION: MOVE\nPATH: a.js\nTO: \"src/b.js\"");
        Assert.Equal(("a.js", "src/b.js"), (move.Path, move.To));
        var search = Read("ACTION: SEARCH\nQUERY: \"fetch(\"");
        Assert.Equal(("fetch(", "."), (search.Query, search.Path));
    }

    [Theory]
    [InlineData("ACTION: DONE\nSUMMARY: First.\nSecond line.", "First.\nSecond line.")]
    [InlineData("ACTION: DONE\nSUMMARY:\nAll files exist.\n<<<END>>>\nBye", "All files exist.")]
    [InlineData("DONE: Added the page.", "Added the page.")]
    [InlineData("ACTION: DONE", "")]
    public void Keeps_the_whole_summary(string reply, string summary) => Assert.Equal(summary, Read(reply).Summary);

    [Fact]
    public void Reads_a_plan_and_ignores_what_follows_it()
    {
        var plan = Read("""
            Here is the plan:
            ACTION: PLAN
            FILES:
            - index.html | page shell
            * **styles.css** - layout
            3. src/app.js: logic
            - [ ] `README.md` — help
            - Write the tests
            <<<END>>>
            ACTION: WRITE
            PATH: README.md
            CONTENT:
            - not-a-file.txt
            <<<END>>>
            """).Plan!;

        Assert.Equal(["index.html", "styles.css", "src/app.js", "README.md"], plan.Select(p => p.Path));
        Assert.Equal(["page shell", "layout", "logic", "help"], plan.Select(p => p.Purpose));
    }

    [Theory]
    [InlineData("a\nb\nconst total = 1;\n", "const total = 1;\nc\n", "a\nb\nconst total = 1;\nc\n")] // repeats the last line
    [InlineData("if (x) {\n  a();\n  }\n", "  }\n}\n", "if (x) {\n  a();\n  }\n  }\n}\n")]            // a bracket is not a repeat
    [InlineData("a\nb\nc\nd\n", "a\nb\nc\nd\ne\n", "a\nb\nc\nd\ne\n")]                              // starts again
    [InlineData("a\n", "b\n", "a\nb\n")]
    public void Joins_the_parts_of_a_long_file(string kept, string next, string whole)
        => Assert.Equal(whole, WorkspaceActionParser.JoinParts(kept, next));
}
