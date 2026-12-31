using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using WebLingo.Cli;
using WebLingo.Conformance.Tests;
using WebLingo.Wasp.Cli;
using Xunit;
namespace WebLingo.Templates.Tests;

/// <summary>
/// WebLingo Forum, <c>Examples.wasp/WebLingoForum</c> (<c>Documents/weblingo-forum.md</c>, section 5): its own tests, run
/// by <c>weblingo test</c>, and the forum served by <c>wasp serve</c>, its database made by its <c>setup.wlg</c>, on SQLite
/// always, and on SQL Server, MySQL and PostgreSQL where they are on this machine, as the other database tests are.
/// </summary>
public sealed class ForumTests
{
    private static string ExamplesWasp()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "Examples.wasp", "WebLingoForum", "site", "web.config")))
        {
            folder = folder.Parent;
        }
        Assert.NotNull(folder);
        return Path.Combine(folder.FullName, "Examples.wasp");
    }

    [Fact]
    public void TheForumsModulesPassTheirOwnTests()
    {
        var tests = Directory.GetFiles(Path.Combine(ExamplesWasp(), "WebLingoForum.Base", "tests"), "*.wlg").Order(StringComparer.Ordinal).ToArray();
        Assert.NotEmpty(tests);
        var (output, error) = (new StringWriter(), new StringWriter());
        var exit = WebLingoCommandLine.Run(["test", .. tests], output, error);
        Assert.True(exit == WebLingoCommandLine.Success, output.ToString() + error);
        Assert.Matches(@"^\d+ passed, 0 failed\.\n$", output.ToString().ReplaceLineEndings("\n"));
    }

    [Fact]
    public Task TheForumIsServedFromSqlite() => ServesTheForumAsync(null, "sqlite");

    [SqlServerFact]
    public async Task TheForumIsServedFromSqlServer()
    {
        var database = "WebLingoForumTests" + Guid.NewGuid().ToString("N");
        var server = new WebLingo.Data.DotNet.DotNetDatabases(
            new Dictionary<string, string> { ["master"] = SqlServerFactAttribute.ConnectionString("master") }, Path.GetTempPath());
        // The server's own time to make a database, or drop it, given five minutes, as on a loaded machine.
        using (var master = server.Open("master")) master.Execute($"CREATE DATABASE [{database}]", [], 300);
        try
        {
            await ServesTheForumAsync(SqlServerFactAttribute.ConnectionString(database), "sqlserver");
        }
        finally
        {
            Microsoft.Data.SqlClient.SqlConnection.ClearAllPools();
            using var master = server.Open("master");
            master.Execute($"IF DB_ID(N'{database}') IS NOT NULL BEGIN ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; "
                           + $"DROP DATABASE [{database}]; END", [], 300);
        }
    }

    [MySqlFact]
    public async Task TheForumIsServedFromMySql()
    {
        var database = DatabaseServer.MySql.MakeDatabase();
        try
        {
            await ServesTheForumAsync(DatabaseServer.MySql.ConnectionString(database), "mysql");
        }
        finally
        {
            DatabaseServer.MySql.DropDatabase(database);
        }
    }

    [PostgreSqlFact]
    public async Task TheForumIsServedFromPostgreSql()
    {
        var database = DatabaseServer.PostgreSql.MakeDatabase();
        try
        {
            await ServesTheForumAsync(DatabaseServer.PostgreSql.ConnectionString(database), "postgresql");
        }
        finally
        {
            DatabaseServer.PostgreSql.DropDatabase(database);
        }
    }

    /// <summary>
    /// A copy of the forum, on the database a connection string names, or on its own SQLite file: its database made by
    /// <c>setup.wlg</c>, as its administrator makes it, then given 30 topics more, one of 45 posts, and served, its mail
    /// sent to the tests' SMTP server; its pages read as a reader reads them, and its members' pages used as a member
    /// uses them.
    /// </summary>
    /// <summary>
    /// Copies <c>WebLingoForum.Base</c>, <c>WebLingoForum</c>, and <c>WebLingoForum2</c> side by side into a temporary
    /// directory (without database or upload files under <c>data/</c>, keeping only <c>data/README.md</c>) so relative
    /// <c>"base": "../../WebLingoForum.Base/site"</c> references resolve identically to the repository checkout.
    /// </summary>
    internal static string CopyForum()
    {
        var examples = ExamplesWasp();
        var copy = Path.Combine(Path.GetTempPath(), "weblingo-forum-" + Guid.NewGuid().ToString("N"));
        foreach (var name in new[] { "WebLingoForum.Base", "WebLingoForum", "WebLingoForum2" })
        {
            var source = Path.Combine(examples, name);
            var target = Path.Combine(copy, name);
            foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(source, file);
                var data = relative.Split(Path.DirectorySeparatorChar).Contains("data");
                if (data && !relative.EndsWith("README.md", StringComparison.Ordinal)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(target, relative))!);
                File.Copy(file, Path.Combine(target, relative));
            }
        }
        return copy;
    }

    /// <summary>
    /// Both <c>WebLingoForum</c> and <c>WebLingoForum2</c> served simultaneously from the same shared
    /// <c>WebLingoForum.Base</c> installation, each with its own SQLite database, uploads, look, texts, and plugins:
    /// verifies completely distinct HTML structure and theme, custom <c>/guidelines</c> page, <c>forum2</c> plugin
    /// shortcodes, strict data isolation between the two sites, and failed-mail handling when no mail server is configured.
    /// </summary>
    [Fact]
    public async Task MultipleForumsAreServedFromTheSameBase()
    {
        var copy = CopyForum();
        try
        {
            var forum1 = Path.Combine(copy, "WebLingoForum");
            var forum2 = Path.Combine(copy, "WebLingoForum2");
            Assert.Equal((WebLingoCommandLine.Success, "Made the forum's database 'forum' on sqlite, version 11, with its administrator Anna.\n", ""),
                Run("run", Path.Combine(forum1, "setup", "setup.wlg"), "name=Anna", "email=anna@example.com", "password=correct-horse",
                    "uploads=" + Path.Combine(forum1, "data", "uploads")));
            Assert.Equal((WebLingoCommandLine.Success, "Made the forum's database 'forum' on sqlite, version 11, with its administrator Anna.\n", ""),
                Run("run", Path.Combine(forum2, "setup", "setup.wlg"), "name=Anna", "email=anna@example.com", "password=correct-horse",
                    "uploads=" + Path.Combine(forum2, "data", "uploads")));

            var server1 = WebLingoWaspServer.Create(Path.Combine(forum1, "site"), 0, new Dictionary<string, string>(), out var error1, out _);
            Assert.True(server1 is not null, error1);
            var server2 = WebLingoWaspServer.Create(Path.Combine(forum2, "site"), 0, new Dictionary<string, string>(), out var error2, out _);
            Assert.True(server2 is not null, error2);
            await server1.StartAsync();
            await server2.StartAsync();
            try
            {
                var address1 = server1.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
                var address2 = server2.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();

                using var browser1 = new Browser(address1);
                using var anna = new Browser(address2);

                // Forum 1: classic light-blue table layout over WebLingoForum.Base.
                var (status1, home1) = await browser1.Get("/");
                Assert.Equal(HttpStatusCode.OK, status1);
                Assert.Contains("<title>Boards · WASP Forum</title>", home1);
                Assert.Contains("--accent: #2a6f97;", home1);
                Assert.Contains("<table class=\"list\">", home1);
                Assert.Contains("Welcome to the forum", home1);
                Assert.DoesNotContain("f2-rail", home1);
                Assert.Equal(HttpStatusCode.NotFound, (await browser1.Get("/guidelines")).Item1);

                // Forum 2: dark editorial sidebar + card-grid layout over the exact same WebLingoForum.Base.
                var (status, home2) = await anna.Get("/");
                Assert.Equal(HttpStatusCode.OK, status);
                Assert.True(home2.IndexOf("</style>", StringComparison.Ordinal) < home2.IndexOf("<link rel=\"stylesheet\" href=\"/css/custom.css\">",
                    StringComparison.Ordinal), home2);
                Assert.Contains("<title>Discussions · Web Lingo Forum 2</title>", home2);
                Assert.Contains("--accent: #e07a22;", home2);
                Assert.Contains("--background: #111317;", home2);
                Assert.Contains("<aside class=\"f2-rail\"", home2);
                Assert.Contains("<div class=\"f2-board-grid\">", home2);
                Assert.Contains("<article class=\"f2-board-card\">", home2);
                Assert.Contains("<a class=\"f2-nav-item\" href=\"/guidelines\">Guidelines</a>", home2);
                Assert.Contains("Web Lingo Forum 2 · Hosted on the shared WebLingo Forum base", home2);
                Assert.Contains("Welcome to Web Lingo Forum 2", home2);
                Assert.Contains("grid-template-columns: 16.5rem", (await anna.Get("/css/custom.css")).Item2);
                Assert.Contains("h1 { font-size: 1.5rem;", (await anna.Get("/css/forum.css")).Item2);

                // Forum 2's custom /guidelines page, board feed, and horizontal post cards.
                var (gStatus, guidelines) = await anna.Get("/guidelines");
                Assert.Equal(HttpStatusCode.OK, gStatus);
                Assert.Contains("<title>Guidelines · Web Lingo Forum 2</title>", guidelines);
                Assert.Contains("<h1>Community Guidelines</h1>", guidelines);

                var (bStatus, board2) = await anna.Get("/board?id=1");
                Assert.Equal(HttpStatusCode.OK, bStatus);
                Assert.Contains("<div class=\"f2-topic-feed\">", board2);
                Assert.Contains("<article class=\"f2-topic-card is-pinned\">", board2);

                var (tStatus, topic2) = await anna.Get("/topic?id=1");
                Assert.Equal(HttpStatusCode.OK, tStatus);
                Assert.Contains("<article class=\"post f2-post\"", topic2);
                Assert.Contains("\U0001F680", topic2);

                // Forum 2 plugin shortcodes & database isolation from Forum 1.
                (status, _, _) = await anna.Post("/account/sign-in", ("name", "Anna"), ("password", "correct-horse"));
                Assert.Equal(HttpStatusCode.OK, status);
                Assert.Contains(":rocket: and :spark:", (await anna.Get("/post/reply?topic=1")).Item2);
                (status, var body, var at) = await anna.Post("/post/reply?topic=1", ("body", "Launch ready :rocket: :spark:"), ("action", "post"));
                Assert.True(status == HttpStatusCode.OK && at.StartsWith("/topic?id=1", StringComparison.Ordinal), at + "\n" + body);
                Assert.Contains("<p>Launch ready \U0001F680 \u2728</p>", body);
                Assert.DoesNotContain("Launch ready", (await browser1.Get("/topic?id=1")).Item2);

                // Drafts work seamlessly in Forum 2 with its dark sidebar navigation and plugin shortcodes.
                (status, body, at) = await anna.Post("/post/reply?topic=1", ("body", "Drafted note :rocket:"), ("action", "draft"));
                Assert.True(status == HttpStatusCode.OK && at.StartsWith("/drafts/edit?id=", StringComparison.Ordinal), at + "\n" + body);
                Assert.Contains("<aside class=\"f2-rail\"", body);
                Assert.Contains("Drafts (1)</a>", body);
                var f2DraftId = Regex.Match(at, "id=(\\d+)").Groups[1].Value;
                (status, body) = await anna.Get("/drafts");
                Assert.Equal(HttpStatusCode.OK, status);
                Assert.Contains("<aside class=\"f2-rail\"", body);
                Assert.Contains("Drafted note :rocket:", body);
                (status, body, at) = await anna.Post($"/drafts/edit?id={f2DraftId}", ("body", "Published note :spark:"), ("action", "post"));
                Assert.True(status == HttpStatusCode.OK && at.StartsWith("/topic?id=1", StringComparison.Ordinal), at + "\n" + body);
                Assert.Contains("<p>Published note \u2728</p>", body);
                Assert.DoesNotContain(" · Edited ", body);
                Assert.Contains(">Drafts</a>", (await anna.Get("/")).Item2);

                // A forum whose wasp.config names no mail server, as Forum 2's: a newcomer is told their mail could not be
                // sent, and not that it was; signing in before confirming, the same.
                using var newcomer = new Browser(address2);
                (status, body, _) = await newcomer.Post("/account/sign-up", ("name", "Dora"), ("email", "dora@example.com"),
                    ("password", "doras-password"), ("passwordAgain", "doras-password"));
                Assert.True(status == HttpStatusCode.OK, body);
                Assert.Contains("We could not send you mail just now.", body);
                Assert.DoesNotContain("We sent a link", body);
                (_, body, _) = await newcomer.Post("/account/sign-in", ("name", "Dora"), ("password", "doras-password"));
                Assert.Contains("Your address is not confirmed yet, and we could not send you a new link just now", body);
                Assert.DoesNotContain("we sent you a new link", body);

                // Anna's mail to Dora, which cannot be sent either: she is told so, and Dora is left in its "To".
                (status, body, _) = await anna.Post("/admin/mail", ("to", "Dora"), ("subject", "Welcome"), ("text", "Hello, Dora."),
                    ("replyToMe", "1"));
                Assert.True(status == HttpStatusCode.OK, body);
                Assert.Contains("The mail could not be sent to those left in To, the forum&#39;s log says why; the others have it.", body);
                Assert.Contains("<input name=\"to\" value=\"Dora\"", body);
                Assert.DoesNotContain("Sent to", body);

                // Each of those mails recorded, none sent, with why, in "Mail sent".
                (status, body) = await anna.Get("/admin/sent");
                Assert.True(status == HttpStatusCode.OK, body);
                Assert.Contains("<td>Written by Anna</td>", body);
                Assert.Contains("<td>Confirming an address</td>", body);
                Assert.Contains("<td>Welcome</td>", body);
                Assert.Contains("Not sent: The message cannot be sent: the configuration names no mail server", body);
                Assert.DoesNotContain("<td>Sent</td>", body);
            }
            finally
            {
                await server2.StopAsync();
                await server1.StopAsync();
            }
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(copy, recursive: true);
        }
    }

    private static async Task ServesTheForumAsync(string? connection, string provider)
    {
        var copy = CopyForum();
        var forum = Path.Combine(copy, "WebLingoForum");
        using var smtp = new SmtpTestServer { Tls = SmtpTestTls.None }.Start();
        try
        {
            var databases = new Dictionary<string, string> { ["forum"] = connection ?? "sqlite:../data/forum.db" };
            if (connection is not null)
            {
                File.WriteAllText(Path.Combine(forum, "setup", "weblingo.config"),
                    JsonSerializer.Serialize(new Dictionary<string, object> { ["databases"] = databases }));
            }
            File.WriteAllText(Path.Combine(forum, "site", "wasp.config"), JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["base"] = "../../WebLingoForum.Base/site",
                ["databases"] = databases,
                ["files"] = new Dictionary<string, object> { ["write"] = new[] { "../data/uploads" } },
                // The tests' own address a trusted proxy's, so that a browser may say it is another client (section 3.4).
                ["proxies"] = new[] { "127.0.0.1", "::1" },
                ["mail"] = new Dictionary<string, object> { ["default"] = new Dictionary<string, object> { ["host"] = "127.0.0.1", ["port"] = smtp.Port, ["tls"] = "none" } }
            }));
            var setup = Path.Combine(forum, "setup", "setup.wlg");
            // Its members' files' folder made by setup.wlg, given as a path of its own, the tests' folder being no forum's.
            var uploads = "uploads=" + Path.Combine(forum, "data", "uploads");
            Assert.Equal((WebLingoCommandLine.Success, $"Made the forum's database 'forum' on {provider}, version 11, with its administrator Anna.\n", ""),
                Run("run", setup, "name=Anna", "email=anna@example.com", "password=correct-horse", uploads));
            Assert.Equal((WebLingoCommandLine.Success, "The forum's database 'forum' is at version 11 already: nothing to do.\n", ""),
                Run("run", setup, uploads));
            Assert.True(Directory.Exists(Path.Combine(forum, "data", "uploads")));

            // 30 topics, each of one post but the first, of 45, on 2 January 2026 and the day before, the last locked; and a
            // second board, the staff's, which guests do not see, and members read only.
            var more = Path.Combine(forum, "setup", "more.wlg");
            File.WriteAllText(more, """
                import { Database } from "std:db";
                import { DateTime } from "std:datetime";
                import { insert } from "../../WebLingoForum.Base/site/lib/sql.wlg";
                import permissions from "../../WebLingoForum.Base/site/lib/permissions.wlg";
                using (var db = await Database.open("forum")) {
                    var anna = (await db.query("SELECT id FROM users WHERE name_key = 'anna'"))[0]["id"];
                    var start = DateTime.utc(2026, 1, 1);
                    var last = 0;
                    for (var i = 1; i <= 30; i++) {
                        var at = start.addHours(i);
                        var topic = await insert(db, "topics", { board_id: 1, user_id: anna, title: $"Topic {i}", created_at: at,
                            post_count: 1, view_count: 0, last_post_id: null, last_post_at: at, pinned: false, locked: i == 30, deleted: false });
                        var count = i == 1 ? 45 : 1;
                        for (var n = 1; n <= count; n++) {
                            last = await insert(db, "posts", { topic_id: topic, user_id: anna, body: $"Post {n} of topic {i}, <b>not bold</b>",
                                created_at: at.addMinutes(n), edited_at: null, edited_by: null, deleted: false });
                        }
                        await db.execute("UPDATE topics SET last_post_id = @post, post_count = @count, last_post_at = @at WHERE id = @id",
                            { post: last, count: count, at: at.addMinutes(count), id: topic });
                    }
                    await db.execute("UPDATE boards SET topic_count = 31, post_count = 75, last_post_id = @post WHERE id = 1", { post: last });
                    await db.execute("UPDATE users SET post_count = 75 WHERE id = @anna", { anna: anna });
                    var staff = await insert(db, "boards", { category_id: 1, name: "Staff", description: "For the forum's staff.",
                        sort_order: 2, topic_count: 0, post_count: 0, last_post_id: null });
                    await permissions.giveDefaults(db, staff);
                    var kind = "SELECT id FROM member_groups WHERE kind = @kind";
                    await db.execute($"UPDATE board_permissions SET can_see = @no, can_read = @no WHERE board_id = @board AND group_id IN ({kind})",
                        { no: false, board: staff, kind: "guests" });
                    await db.execute("UPDATE board_permissions SET can_start = @no, can_reply = @no, can_edit = @no, can_delete = @no "
                        + $"WHERE board_id = @board AND group_id IN ({kind})", { no: false, board: staff, kind: "members" });
                }
                """);
            Assert.Equal((WebLingoCommandLine.Success, "", ""), Run("run", more));

            var server = WebLingoWaspServer.Create(Path.Combine(forum, "site"), 0, new Dictionary<string, string>(), out var error, out _);
            Assert.True(server is not null, error);
            await server.StartAsync();
            try
            {
                var address = server.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
                using var client = new HttpClient { BaseAddress = new Uri(address) };
                // A page's text, its line breaks LF, whichever its templates' files have: a checkout on Windows may give them CRLF.
                async Task<string> Page(string path, HttpStatusCode status = HttpStatusCode.OK)
                {
                    var response = await client.GetAsync(path);
                    var body = (await response.Content.ReadAsStringAsync()).ReplaceLineEndings("\n");
                    Assert.True(response.StatusCode == status, path + ": " + response.StatusCode + "\n" + body);
                    return body;
                }

                // The front page: the category, its board, its counts and its latest post.
                var home = await Page("/");
                Assert.Contains("<title>Boards · WASP Forum</title>", home);
                Assert.Contains("--accent: #2a6f97;", home);
                Assert.Contains("<section class=\"category\" id=\"category-1\">\n  <h2>General</h2>", home);
                Assert.Contains("<a class=\"board\" href=\"/board?id=1\">Welcome</a>", home);
                Assert.Contains("<ol>\n    <li><span class=\"home\" aria-current=\"page\">Home</span></li>\n  </ol>", home);
                Assert.Contains("<td class=\"count\">31 topics<br>75 posts</td>", home);
                Assert.Contains("<a href=\"/topic?id=31\">Topic 30</a><br>\n    <span class=\"note\">by Anna, 2 January 2026, 06:01</span>", home);

                // A board: the pinned topic first, then the latest; 25 of 31 topics on its first page, the rest on its second.
                var board = await Page("/board?id=1");
                Assert.Contains("<li><a class=\"home\" href=\"/\">Home</a></li>\n    <li><a href=\"/#category-1\">General</a></li>\n"
                    + "    <li><span aria-current=\"page\">Welcome</span></li>", board);
                var welcome = board.IndexOf("Welcome to the forum", StringComparison.Ordinal);
                var thirtieth = board.IndexOf(">Topic 30<", StringComparison.Ordinal);
                var seventh = board.IndexOf(">Topic 7<", StringComparison.Ordinal);
                Assert.True(welcome > 0 && welcome < thirtieth && thirtieth < seventh, board);
                Assert.DoesNotContain(">Topic 6<", board);
                Assert.Contains("<strong aria-current=\"page\">1</strong>", board);
                Assert.Contains("<a rel=\"next\" href=\"/board?id=1&amp;page=2\">Next</a>", board);
                Assert.Contains("<span class=\"tag\">Locked</span>", board);
                Assert.Contains("Started by Anna, 2 January 2026, 06:00", board);
                var second = await Page("/board?id=1&page=2");
                Assert.Contains(">Topic 6<", second);
                Assert.Contains(">Topic 1<", second);
                Assert.DoesNotContain(">Topic 7<", second);
                Assert.Contains("<td class=\"count\">44 replies<br>0 views</td>", second);
                // A page past the last is the last, but for the link to sign in, which comes back to the page asked for.
                Assert.Equal(second, (await Page("/board?id=1&page=9")).Replace("page%3D9", "page%3D2"));

                // A topic: 20 of its 45 posts a page, numbered, its text escaped, its views counted.
                var topic = await Page("/topic?id=2&page=3");
                Assert.Contains("<title>Topic 1 · WASP Forum</title>", topic);
                Assert.Contains("<li><a href=\"/board?id=1\">Welcome</a></li>", topic);
                Assert.Contains("<a href=\"#post-", topic);
                Assert.Contains(">#41</a>", topic);
                Assert.Contains(">#45</a>", topic);
                Assert.DoesNotContain(">#40</a>", topic);
                Assert.Contains("Post 45 of topic 1, &lt;b&gt;not bold&lt;/b&gt;", topic);
                Assert.Contains("<span class=\"note\">75 posts</span>", topic);
                Assert.Contains("<a rel=\"prev\" href=\"/topic?id=2&amp;page=2\">Previous</a>", topic);
                // Counted once for each reader, the topics its browser has had counted kept in a cookie of the forum's own.
                await Page("/topic?id=2");
                Assert.Contains("<td class=\"count\">44 replies<br>1 view</td>", await Page("/board?id=1&page=2"));
                using (var another = new HttpClient { BaseAddress = new Uri(address) })
                {
                    using var viewed = await another.GetAsync("/topic?id=2");
                    Assert.Contains("viewed=2; Path=/topic; HttpOnly; SameSite=Lax", viewed.Headers.GetValues("Set-Cookie"));
                }
                Assert.Contains("<td class=\"count\">44 replies<br>2 views</td>", await Page("/board?id=1&page=2"));
                Assert.Contains("This topic is locked: it takes no more replies.", await Page("/topic?id=31"));

                // What is not there, and what is never served.
                Assert.Contains("<h1>No such topic</h1>", await Page("/topic?id=99", HttpStatusCode.NotFound));
                Assert.Contains("<h1>No such board</h1>", await Page("/board?id=x", HttpStatusCode.NotFound));
                await Page("/lib/sql.wlg", HttpStatusCode.NotFound);

                var (bob, annaId, bobId) = await MembersAsync(address, smtp);
                using (bob)
                {
                    using var anna = await WritingAsync(address, smtp, bob, bobId);
                    await ModerationAsync(address, anna, bob, annaId, bobId);
                    await AdministrationAsync(address, anna, bob, annaId, bobId);
                    await MessagesAsync(address, anna, bob, annaId);
                    await SearchAsync(address, bob);
                    await FilesAsync(address, forum, anna, bob, annaId, bobId);
                    await AnnouncementAsync(anna, bob);
                    await MembersOnlyBoardAsync(address, anna, bob);
                    await BoardOffLineAsync(address, anna, bob);
                    await AdministratorsMailAsync(address, smtp, anna, bob, bobId);
                    await SignUpAgainAsync(address, smtp, anna);
                    await DraftsAsync(address, anna, bob);
                }
            }
            finally
            {
                await server.StopAsync();
            }
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(copy, recursive: true);
        }
    }

    /// <summary>
    /// A browser of the forum's, its cookies its own: a page's status and text, its line breaks LF, and, where it was sent
    /// on, the path it came to; and a form posted with the token against cross-site request forgery its page gives.
    /// </summary>
    private sealed class Browser(string address) : IDisposable
    {
        public HttpClient Client { get; } = new(new HttpClientHandler { CookieContainer = new CookieContainer() }) { BaseAddress = new Uri(address) };

        public async Task<(HttpStatusCode, string)> Get(string path)
        {
            var (status, body, _) = await Visit(path);
            return (status, body);
        }

        public async Task<(HttpStatusCode, string, string)> Visit(string path)
        {
            var response = await Client.GetAsync(path);
            return (response.StatusCode, (await response.Content.ReadAsStringAsync()).ReplaceLineEndings("\n"), response.RequestMessage!.RequestUri!.PathAndQuery);
        }

        public async Task<(HttpStatusCode, string, string)> Post(string path, params (string, string)[] fields)
        {
            var token = await TokenFor(path);
            var response = await Client.PostAsync(path, new FormUrlEncodedContent([new("csrfToken", token), .. fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2))]));
            return (response.StatusCode, (await response.Content.ReadAsStringAsync()).ReplaceLineEndings("\n"), response.RequestMessage!.RequestUri!.PathAndQuery);
        }

        /// <summary>A form posted as <c>multipart/form-data</c>, its fields, then its files, each its input's name, its name and its bytes.</summary>
        public async Task<(HttpStatusCode, string, string)> PostFiles(string path, (string, string)[] fields, params (string Input, string Name, byte[] Bytes)[] files)
        {
            using var content = new MultipartFormDataContent { { new StringContent(await TokenFor(path)), "csrfToken" } };
            foreach (var (name, value) in fields) content.Add(new StringContent(value), name);
            foreach (var (input, name, bytes) in files) content.Add(new ByteArrayContent(bytes), input, name);
            var response = await Client.PostAsync(path, content);
            return (response.StatusCode, (await response.Content.ReadAsStringAsync()).ReplaceLineEndings("\n"), response.RequestMessage!.RequestUri!.PathAndQuery);
        }

        /// <summary>
        /// The token the form's page gives, the header's for signing out, as a browser has it before it posts; the front
        /// page's header's where the path has no page of its own, a handler's.
        /// </summary>
        private async Task<string> TokenFor(string path)
        {
            var page = path == "/account/sign-out" ? "/"
                : path.Contains('?') && !path.StartsWith("/account/sign-in", StringComparison.Ordinal) ? path : path.Split('?')[0];
            var token = Token((await Get(page)).Item2);
            return token.Length == 0 ? Token((await Get("/")).Item2) : token;
        }

        private static string Token(string page) => Regex.Match(page, "name=\"csrfToken\" value=\"([0-9a-f]{32})\"").Groups[1].Value;

        public void Dispose() => Client.Dispose();
    }

    /// <summary>
    /// The members' pages, as a newcomer, Bob, uses them: signing up, their address confirmed by the link mailed to them,
    /// their profile's time zone, signing out and in, too many failed sign-ins, a password reset by mail; and the members'
    /// list. Each form's token against cross-site request forgery read from the form, as a browser sends it. Gives Bob's
    /// browser, Bob signed in.
    /// </summary>
    /// <summary>Extracts a member's 22-character Base-62 GUID id from a member or admin list link.</summary>
    private static string MemberId(string page, string name)
    {
        var match = Regex.Match(page, $"href=\"/(?:members|admin)/member\\?id=([0-9A-Za-z]{{22}})\">{Regex.Escape(name)}</a>");
        Assert.True(match.Success, $"No 22-char Base-62 member link for {name} in:\n{page}");
        return match.Groups[1].Value;
    }

    private static async Task<(Browser, string, string)> MembersAsync(string address, SmtpTestServer smtp)
    {
        var bob = new Browser(address);
        Task<(HttpStatusCode, string)> Get(string path) => bob.Get(path);
        Task<(HttpStatusCode, string, string)> Post(string path, params (string, string)[] fields) => bob.Post(path, fields);
        string Link(int message, string page)
        {
            var mail = smtp.Messages[message].Replace("=\r\n", "").Replace("=3D", "=");
            return Regex.Match(mail, "/account/" + page + "\\?token=([0-9a-f]{64})").Value;
        }

        // Signing up: a form that is wrong said so, a name taken refused, then Bob made and mailed a link.
        var (status, body, _) = await Post("/account/sign-up", ("name", "Bob"), ("email", "bob@example.com"), ("password", "bobs-password"), ("passwordAgain", "other"));
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("The two passwords differ.", body);
        Assert.Contains("value=\"bob@example.com\"", body);
        (status, body, _) = await Post("/account/sign-up", ("name", "anna"), ("email", "ANNA@example.com"), ("password", "bobs-password"), ("passwordAgain", "bobs-password"));
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("That name is someone&#39;s already.", body);
        Assert.DoesNotContain("That address has an account already", body);
        (status, body, _) = await Post("/account/sign-up", ("name", "Bob"), ("email", "bob@example.com"), ("password", "bobs-password"), ("passwordAgain", "bobs-password"));
        Assert.True(status == HttpStatusCode.OK, body);
        Assert.Contains("We sent a link to bob@example.com.", body);
        Assert.Single(smtp.Messages);
        Assert.Contains("Subject: Confirm your address for WASP Forum", smtp.Messages[0]);
        Assert.Contains("To: bob@example.com", smtp.Messages[0]);
        var confirm = Link(0, "confirm");
        Assert.StartsWith("/account/confirm?token=", confirm);

        // Signing in before confirming: a new link mailed; the first still confirms, once, and signs Bob in.
        (status, body, _) = await Post("/account/sign-in", ("name", "bob"), ("password", "bobs-password"));
        Assert.Contains("Your address is not confirmed yet: we sent you a new link, to bob@example.com.", body);
        Assert.Equal(2, smtp.Messages.Count);
        (status, body) = await Get(confirm);
        Assert.True(status == HttpStatusCode.OK, body);
        Assert.Contains("Your address is confirmed, and you are signed in. Welcome, Bob.", body);
        (status, body) = await Get(confirm);
        Assert.Equal(HttpStatusCode.NotFound, status);
        Assert.Contains("That link is not valid any more", body);
        (_, body) = await Get("/");
        Assert.Contains("<a href=\"/account/profile\">Profile</a>", body);
        Assert.DoesNotContain(">Sign in<", body);

        // The profile: a time zone, Warsaw's, in which the board's dates then show; one the server does not know refused.
        (status, body, var at) = await Post("/account/profile", ("action", "profile"), ("timeZone", "Europe/Warsaw"), ("language", "en"), ("signature", "Bob, of Lodz."));
        Assert.True(status == HttpStatusCode.OK && at == "/account/profile?saved=1", at + "\n" + body);
        Assert.Contains("Your profile is saved.", body);
        Assert.Contains("value=\"Europe/Warsaw\"", body);
        Assert.Contains("Started by Anna, 2 January 2026, 07:00", (await Get("/board?id=1")).Item2);
        (status, body, _) = await Post("/account/profile", ("action", "profile"), ("timeZone", "Mars/Olympus"), ("language", ""), ("signature", ""));
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("That is not a time zone this server knows.", body);

        // A form whose token is not the browser's refused; signing out, and the header says so.
        var refused = await bob.Client.PostAsync("/account/profile", new FormUrlEncodedContent([new("csrfToken", "0".PadLeft(32, '0')), new("action", "profile")]));
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("This form has expired: send it again.", await refused.Content.ReadAsStringAsync());
        (status, body, at) = await Post("/account/sign-out");
        Assert.Equal((HttpStatusCode.OK, "/"), (status, at));
        Assert.Contains(">Sign in</a>", body);
        Assert.Equal(HttpStatusCode.OK, (await Get("/account/profile")).Item1);
        Assert.EndsWith("/account/sign-in?back=/account/profile", (await bob.Visit("/account/profile")).Item3);

        // Signing in, back where Bob was, but never to another site; five failures make the sixth wait, even with the right
        // password.
        (status, body, at) = await Post("/account/sign-in?back=/topic?id=2", ("name", "bob@example.com"), ("password", "bobs-password"));
        Assert.Equal((HttpStatusCode.OK, "/topic?id=2"), (status, at));
        await Post("/account/sign-out");
        (status, body, at) = await Post("/account/sign-in?back=//attacker.example/", ("name", "Bob"), ("password", "bobs-password"));
        Assert.Equal((HttpStatusCode.OK, "/"), (status, at));
        await Post("/account/sign-out");
        for (var i = 0; i < 5; i++)
        {
            (status, body, _) = await Post("/account/sign-in", ("name", "Bob"), ("password", "wrong-password"));
            Assert.Equal(HttpStatusCode.BadRequest, status);
            Assert.Contains("That name or address and that password do not match.", body);
        }
        (status, body, _) = await Post("/account/sign-in", ("name", "Bob"), ("password", "bobs-password"));
        Assert.Equal((HttpStatusCode)429, status);
        Assert.Contains("Too many sign-ins to that account failed", body);
        (status, body, _) = await Post("/account/sign-in", ("name", "Nobody"), ("password", "bobs-password"));
        Assert.Contains("That name or address and that password do not match.", body);

        // Failed sign-ins counted for each address too, to any name, a member's or not: from one client, behind the
        // trusted proxy, 20 make the next wait, Bob's right password included, the other clients' going on.
        using (var elsewhere = new Browser(address))
        {
            elsewhere.Client.DefaultRequestHeaders.Add("X-Forwarded-For", "203.0.113.9");
            for (var i = 0; i < 20; i++)
            {
                (status, body, _) = await elsewhere.Post("/account/sign-in", ("name", $"nobody{i}"), ("password", "guess"));
                Assert.Equal(HttpStatusCode.BadRequest, status);
            }
            (status, body, _) = await elsewhere.Post("/account/sign-in", ("name", "Anna"), ("password", "correct-horse"));
            Assert.Equal((HttpStatusCode)429, status);
            Assert.Contains("Too many sign-ins from your address failed lately: wait 15 minutes.", body);
        }

        // A password reset by mail, for a member's address only, the answer the same for any; the new password signs
        // Bob in, and the failures are forgotten.
        (status, body, _) = await Post("/account/forgot", ("email", "nobody@example.com"));
        Assert.Contains("If nobody@example.com is a member&#39;s, we sent it a link", body);
        Assert.Equal(2, smtp.Messages.Count);
        (status, body, _) = await Post("/account/forgot", ("email", "BOB@example.com"));
        Assert.Contains("If BOB@example.com is a member&#39;s, we sent it a link", body);
        Assert.Equal(3, smtp.Messages.Count);
        Assert.Contains("Subject: Reset your password for WASP Forum", smtp.Messages[2]);
        var reset = Link(2, "reset");
        (status, body, _) = await Post(reset, ("token", reset[^64..]), ("password", "new-password"), ("passwordAgain", "new-pass"));
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("The two passwords differ.", body);
        (status, body, at) = await Post(reset, ("token", reset[^64..]), ("password", "new-password"), ("passwordAgain", "new-password"));
        Assert.Equal((HttpStatusCode.OK, "/"), (status, at));
        Assert.Contains(">Bob</a>", body);
        Assert.Equal(HttpStatusCode.NotFound, (await Get(reset)).Item1);
        await Post("/account/sign-out");
        (status, body, at) = await Post("/account/sign-in", ("name", "Bob"), ("password", "new-password"));
        Assert.Equal((HttpStatusCode.OK, "/"), (status, at));

        // The members, by name, and one member's page; legacy integer and invalid user ids are rejected.
        (_, body) = await Get("/members");
        var table = body[body.IndexOf("<table class=\"list members\">", StringComparison.Ordinal)..];
        Assert.True(table.IndexOf(">Anna</a>", StringComparison.Ordinal) is > 0 and var anna && anna < table.IndexOf(">Bob</a>", StringComparison.Ordinal), body);
        var annaId = MemberId(table, "Anna");
        var bobId = MemberId(table, "Bob");
        Assert.NotEqual(annaId, bobId);
        (_, body) = await Get($"/members/member?id={bobId}");
        Assert.Contains("<h1>Bob</h1>", body);
        Assert.Contains("Bob, of Lodz.", body);
        Assert.Equal(HttpStatusCode.NotFound, (await Get("/members/member?id=2")).Item1);
        Assert.Equal(HttpStatusCode.NotFound, (await Get("/members/member?id=99")).Item1);
        Assert.Equal(HttpStatusCode.NotFound, (await Get("/members/member?id=0000000000000000000000")).Item1);
        Assert.Equal(HttpStatusCode.NotFound, (await Get("/members/member?id=zzzzzzzzzzzzzzzzzzzzzz")).Item1);
        return (bob, annaId, bobId);
    }

    /// <summary>
    /// Writing, as Bob and Anna write: a topic started after its preview; a quote, replies, and the mail a watcher gets of
    /// them, once until they read the topic again; what is new to a member, and their first new post; a post and a title
    /// edited, a reply deleted, and a topic deleted with its only post, every count kept; and what a guest, a locked topic,
    /// another's post and a form from elsewhere are refused. Bob signed in, as the members' walk leaves him; gives Anna's
    /// browser, Anna signed in.
    /// </summary>
    private static async Task<Browser> WritingAsync(string address, SmtpTestServer smtp, Browser bob, string bobId)
    {
        string Mail(int message) => smtp.Messages[message].Replace("=\r\n", "").Replace("=3D", "=");

        // A guest is sent to sign in first, and offered to; a topic has no form for them.
        using (var guest = new Browser(address))
        {
            Assert.Equal("/account/sign-in?back=/post/new?board=1", (await guest.Visit("/post/new?board=1")).Item3);

            // The members' list and a member's page are for members alone: a guest is sent to sign in, and the header
            // does not offer them.
            Assert.Equal("/account/sign-in?back=/members?page=2", (await guest.Visit("/members?page=2")).Item3);
            Assert.Equal($"/account/sign-in?back=/members/member?id={bobId}", (await guest.Visit($"/members/member?id={bobId}")).Item3);
            Assert.DoesNotContain("href=\"/members", (await guest.Get("/board?id=1")).Item2);
            Assert.Contains("<a href=\"/members\">Members</a>", (await bob.Get("/board?id=1")).Item2);
            Assert.Contains("Sign in to start a topic", (await guest.Get("/board?id=1")).Item2);
            var (_, page) = await guest.Get("/topic?id=2");
            Assert.Contains("Sign in to reply", page);
            Assert.DoesNotContain("id=\"reply\"", page);
            Assert.DoesNotContain("/post/reply?", page);
        }

        // Bob's preview: the post as it will look, its HTML escaped, nothing kept; a topic without a title refused; then
        // the topic, which he watches.
        var mails = smtp.Messages.Count;
        const string tea = "**Tea**, of course.\r\n\r\n<script>alert(1)</script>";
        Assert.Contains("<a class=\"button\" href=\"/post/new?board=1\">New topic</a>", (await bob.Get("/board?id=1")).Item2);
        var (status, body, at) = await bob.Post("/post/new?board=1", ("title", "Tea or coffee"), ("body", tea), ("action", "preview"));
        Assert.True(status == HttpStatusCode.OK, body);
        Assert.Contains("<p><strong>Tea</strong>, of course.</p>\n<p>&lt;script&gt;alert(1)&lt;/script&gt;</p>", body);
        Assert.DoesNotContain("<script>alert", body);
        Assert.Contains(">**Tea**, of course.\n\n&lt;script&gt;alert(1)&lt;/script&gt;</textarea>", body);
        // The text is a textarea, which the forum's script makes MarkdownEditor.Web's editor where the editor is there.
        Assert.Contains("<textarea name=\"body\" rows=\"12\" required maxlength=\"20000\" data-markdown>", body);
        Assert.Contains("<script type=\"module\" src=\"/js/forum-editor.js\"></script>", body);
        Assert.Contains("import('./markdown-editor/index.js')", (await bob.Get("/js/forum-editor.js")).Item2);
        Assert.Contains("<td class=\"count\">31 topics<br>75 posts</td>", (await bob.Get("/")).Item2);
        (status, body, _) = await bob.Post("/post/new?board=1", ("title", " "), ("body", tea), ("action", "post"));
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("A topic needs a title.", body);
        (status, body, at) = await bob.Post("/post/new?board=1", ("title", "Tea or coffee"), ("body", tea), ("action", "post"));
        Assert.True(status == HttpStatusCode.OK && at == "/topic?id=32", at + "\n" + body);
        Assert.Contains("<h1>Tea or coffee</h1>", body);
        Assert.Contains("<div class=\"body\"><p><strong>Tea</strong>, of course.</p>\n<p>&lt;script&gt;alert(1)&lt;/script&gt;</p>\n</div>", body);
        Assert.Contains("<div class=\"signature\"><p>Bob, of Lodz.</p>\n</div>", body);
        Assert.Contains(">Stop watching</button>", body);
        var home = (await bob.Get("/")).Item2;
        Assert.Contains("<td class=\"count\">32 topics<br>76 posts</td>", home);
        Assert.Contains("<a href=\"/topic?id=32\">Tea or coffee</a><br>\n    <span class=\"note\">by Bob,", home);

        // Anna finds the topic new, and is taken to its first new post; then it is new no more.
        var anna = new Browser(address);
        (status, body, at) = await anna.Post("/account/sign-in", ("name", "Anna"), ("password", "correct-horse"));
        Assert.Equal((HttpStatusCode.OK, "/"), (status, at));
        (_, body) = await anna.Get("/board?id=1");
        Assert.Contains("<a class=\"tag new\" href=\"/topic?id=32&amp;unread=1\">New</a>", body);
        Assert.Single(Regex.Matches(body, "class=\"tag new\""));
        Assert.Equal("/topic?id=32", (await anna.Visit("/topic?id=32&unread=1")).Item3);
        Assert.DoesNotContain("class=\"tag new\"", (await anna.Get("/board?id=1")).Item2);

        // Anna quotes Bob, who watches the topic he started, and is mailed of her reply; of her next, not, until he has read
        // the topic again.
        (_, body) = await anna.Get("/post/reply?topic=32&quote=76");
        Assert.Contains(">&gt; **Bob** wrote:\n&gt; **Tea**, of course.\n&gt;\n&gt; &lt;script&gt;alert(1)&lt;/script&gt;\n\n</textarea>", body);
        (status, body, at) = await anna.Post("/post/reply?topic=32", ("body", "> **Bob** wrote:\n> Tea\n\nCoffee, *always*."), ("action", "post"));
        Assert.True(status == HttpStatusCode.OK && at == "/topic?id=32", at + "\n" + body);
        Assert.Contains("<blockquote>\n<p><strong>Bob</strong> wrote:<br>\nTea</p>\n</blockquote>\n<p>Coffee, <em>always</em>.</p>", body);
        Assert.Equal(mails + 1, smtp.Messages.Count);
        Assert.Contains("Subject: Anna replied to Tea or coffee", Mail(mails));
        Assert.Contains("To: bob@example.com", Mail(mails));
        Assert.Contains("/topic?id=32&unread=1", Mail(mails));
        await anna.Post("/post/reply?topic=32", ("body", "Or tea."), ("action", "post"));
        Assert.Equal(mails + 1, smtp.Messages.Count);
        Assert.Equal("/topic?id=32", (await bob.Visit("/topic?id=32&unread=1")).Item3);
        await anna.Post("/post/reply?topic=32", ("body", "Both, then."), ("action", "post"));
        Assert.Equal(mails + 2, smtp.Messages.Count);

        // Bob edits his post, and the topic's title with it, the first post's; Anna's posts are not his to change, nor his
        // first post his to delete while the topic has replies.
        Assert.Contains("name=\"title\" value=\"Tea or coffee\"", (await bob.Get("/post/edit?id=76")).Item2);
        (status, body, at) = await bob.Post("/post/edit?id=76", ("title", "Tea, or coffee?"), ("body", "Tea, *of course*."), ("action", "post"));
        Assert.True(status == HttpStatusCode.OK && at == "/topic?id=32", at + "\n" + body);
        Assert.Contains("<h1>Tea, or coffee?</h1>", body);
        Assert.Contains("<p>Tea, <em>of course</em>.</p>", body);
        Assert.Contains(" · Edited ", body);
        Assert.Contains("href=\"/post/edit?id=76\"", body);
        Assert.DoesNotContain("href=\"/post/edit?id=77\"", body);
        Assert.DoesNotContain("href=\"/post/delete?id=76\"", body);
        Assert.Contains("href=\"/post/reply?topic=32&amp;quote=77\"", body);
        (status, body) = await bob.Get("/post/edit?id=77");
        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Contains("Only its author may change a post.", body);
        (status, body) = await bob.Get("/post/delete?id=76");
        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Contains("A topic&#39;s first post cannot be deleted while the topic has replies.", body);

        // Bob stops watching, and is mailed of no more replies; Anna deletes her last.
        (status, body, at) = await bob.Post("/post/watch", ("topic", "32"), ("action", "unwatch"));
        Assert.Equal((HttpStatusCode.OK, "/topic?id=32"), (status, at));
        Assert.Contains(">Watch this topic</button>", body);
        await anna.Post("/post/reply?topic=32", ("body", "Gone soon."), ("action", "post"));
        Assert.Equal(mails + 2, smtp.Messages.Count);
        (_, body) = await anna.Get("/post/delete?id=80");
        Assert.Contains("Delete this post?", body);
        Assert.Contains("<p>Gone soon.</p>", body);
        Assert.DoesNotContain("the topic is deleted with it", body);
        (status, body, at) = await anna.Post("/post/delete?id=80");
        Assert.Equal((HttpStatusCode.OK, "/topic?id=32"), (status, at));
        Assert.DoesNotContain("Gone soon.", body);
        Assert.Contains("<td class=\"count\">32 topics<br>79 posts</td>", (await anna.Get("/")).Item2);

        // A topic whose only post is deleted is deleted with it, and the board's counts and latest post with it.
        (status, body, at) = await bob.Post("/post/new?board=1", ("title", "Short-lived"), ("body", "Alone."), ("action", "post"));
        Assert.Equal((HttpStatusCode.OK, "/topic?id=33"), (status, at));
        Assert.Contains("It is the topic&#39;s only post: the topic is deleted with it.", (await bob.Get("/post/delete?id=81")).Item2);
        (status, body, at) = await bob.Post("/post/delete?id=81");
        Assert.Equal((HttpStatusCode.OK, "/board?id=1"), (status, at));
        Assert.Equal(HttpStatusCode.NotFound, (await bob.Get("/topic?id=33")).Item1);
        home = (await bob.Get("/")).Item2;
        Assert.Contains("<td class=\"count\">32 topics<br>79 posts</td>", home);
        Assert.Contains("<a href=\"/topic?id=32\">Tea, or coffee?</a>", home);
        Assert.Contains("<li>1 post</li>", (await bob.Get($"/members/member?id={bobId}")).Item2);

        // A locked topic takes no replies; a form whose token is not the browser's is refused, and nothing is kept.
        (_, body) = await bob.Get("/topic?id=31");
        Assert.DoesNotContain("id=\"reply\"", body);
        Assert.DoesNotContain("/post/reply?topic=31", body);
        (status, body) = await bob.Get("/post/reply?topic=31");
        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Contains("This topic is locked: it takes no more replies.", body);
        var refused = await bob.Client.PostAsync("/post/new?board=1", new FormUrlEncodedContent(
            [new("csrfToken", "0".PadLeft(32, '0')), new("title", "x"), new("body", "x"), new("action", "post")]));
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("This form has expired: send it again.", await refused.Content.ReadAsStringAsync());
        Assert.Contains("<td class=\"count\">32 topics<br>79 posts</td>", (await bob.Get("/")).Item2);
        return anna;
    }

    /// <summary>
    /// Permissions and moderation: the staff's board, which a guest does not see and Bob reads but may not write on; a post
    /// Bob reports, and Anna, an administrator, resolves; his topic locked, pinned, unlocked, moved and back, deleted and
    /// restored; his post edited, and a reply of his deleted and restored from the log; and Bob banned, which keeps him from
    /// signing in, and the ban lifted. Each of Anna's actions in the moderation log.
    /// </summary>
    private static async Task ModerationAsync(string address, Browser anna, Browser bob, string annaId, string bobId)
    {
        // What each may see and do: the staff's board hidden from a guest; Bob reads it, but may not start a topic there;
        // Anna, an administrator, may, and moderates.
        using (var guest = new Browser(address))
        {
            Assert.DoesNotContain(">Staff</a>", (await guest.Get("/")).Item2);
            Assert.Equal(HttpStatusCode.NotFound, (await guest.Get("/board?id=2")).Item1);
        }
        var (status, body) = await bob.Get("/board?id=2");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.DoesNotContain("/post/new?board=2", body);
        Assert.DoesNotContain(">Moderation</a>", body);
        (status, body) = await bob.Get("/post/new?board=2");
        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Contains("Your groups may not start topics on this board.", body);
        Assert.Equal(HttpStatusCode.Forbidden, (await bob.Get("/mod/reports")).Item1);
        Assert.Contains("<a class=\"button\" href=\"/post/new?board=2\">New topic</a>", (await anna.Get("/board?id=2")).Item2);
        Assert.Contains("<a href=\"/mod/reports\">Moderation</a>", (await anna.Get("/")).Item2);

        // Bob reports Anna's post; Anna finds the report, and resolves it.
        (status, body, var at) = await bob.Post("/post/report?id=77", ("reason", "Coffee? Really?"));
        Assert.True(status == HttpStatusCode.OK, body);
        Assert.Contains("Thank you: the moderators will look at it.", body);
        (_, body) = await anna.Get("/mod/reports");
        Assert.Contains("<p class=\"reason\">Coffee? Really?</p>", body);
        Assert.Contains("Reported by Bob,", body);
        var report = Regex.Match(body, "name=\"report\" value=\"(\\d+)\"").Groups[1].Value;
        (status, body, at) = await anna.Post("/mod/reports", ("report", report));
        Assert.Equal((HttpStatusCode.OK, "/mod/reports"), (status, at));
        Assert.Contains("There are no reports to deal with.", body);

        // Anna locks Bob's topic: Bob may no longer reply, nor edit his post; Anna, its moderator, still may. Pinned, it comes
        // first on its board; then unlocked.
        (status, body, at) = await anna.Post("/mod/topic", ("topic", "32"), ("action", "lock"));
        Assert.Equal((HttpStatusCode.OK, "/topic?id=32"), (status, at));
        Assert.Contains("This topic is locked: it takes no more replies.", body);
        Assert.Contains("<button name=\"action\" value=\"unlock\" class=\"secondary\">Unlock</button>", body);
        Assert.Equal(HttpStatusCode.Forbidden, (await bob.Get("/post/reply?topic=32")).Item1);
        (status, body) = await bob.Get("/post/edit?id=76");
        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Contains("This topic is locked: its posts cannot be changed.", body);
        Assert.Equal(HttpStatusCode.OK, (await anna.Get("/post/edit?id=76")).Item1);
        await anna.Post("/mod/topic", ("topic", "32"), ("action", "pin"));
        await anna.Post("/mod/topic", ("topic", "32"), ("action", "unlock"));
        (_, body) = await bob.Get("/board?id=1");
        Assert.True(body.IndexOf(">Tea, or coffee?<", StringComparison.Ordinal) is > 0 and var tea
                    && tea < body.IndexOf(">Welcome to the forum<", StringComparison.Ordinal), body);

        // Anna edits Bob's post.
        (status, body, at) = await anna.Post("/post/edit?id=76", ("title", "Tea, or coffee?"), ("body", "Tea, *of course*. (Edited.)"), ("action", "post"));
        Assert.True(status == HttpStatusCode.OK && at == "/topic?id=32", at + "\n" + body);
        Assert.Contains("<p>Tea, <em>of course</em>. (Edited.)</p>", body);

        // Anna moves the topic to the staff's board, where Bob reads it but may not reply, and back; each board's counts
        // move with it.
        (status, body, at) = await anna.Post("/mod/topic", ("topic", "32"), ("action", "move"), ("board", "2"));
        Assert.Equal((HttpStatusCode.OK, "/topic?id=32"), (status, at));
        Assert.Contains("<li><a href=\"/board?id=2\">Staff</a></li>", body);
        var home = (await anna.Get("/")).Item2;
        Assert.Contains("<td class=\"count\">31 topics<br>75 posts</td>", home);
        Assert.Contains("<td class=\"count\">1 topic<br>4 posts</td>", home);
        (status, body) = await bob.Get("/topic?id=32");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.DoesNotContain("id=\"reply\"", body);
        Assert.DoesNotContain("/post/edit?id=76", body);
        await anna.Post("/mod/topic", ("topic", "32"), ("action", "move"), ("board", "1"));
        Assert.Contains("<td class=\"count\">32 topics<br>79 posts</td>", (await anna.Get("/")).Item2);

        // Anna deletes the topic, which then only its moderators see, and restores it.
        (status, body, at) = await anna.Post("/mod/topic", ("topic", "32"), ("action", "delete"));
        Assert.Equal((HttpStatusCode.OK, "/board?id=1"), (status, at));
        Assert.Equal(HttpStatusCode.NotFound, (await bob.Get("/topic?id=32")).Item1);
        Assert.Contains("This topic is off-line: only its board&#39;s moderators see it.", (await anna.Get("/topic?id=32")).Item2);
        Assert.Contains("<td class=\"count\">31 topics<br>75 posts</td>", (await anna.Get("/")).Item2);
        await anna.Post("/mod/topic", ("topic", "32"), ("action", "restore"));
        Assert.Equal(HttpStatusCode.OK, (await bob.Get("/topic?id=32")).Item1);

        // Anna deletes a reply of Bob's, then restores it from the moderation log.
        (status, body, at) = await bob.Post("/post/reply?topic=32", ("body", "Tea!"), ("action", "post"));
        Assert.True(status == HttpStatusCode.OK && at == "/topic?id=32", at + "\n" + body);
        (status, body, at) = await anna.Post("/post/delete?id=82");
        Assert.Equal((HttpStatusCode.OK, "/topic?id=32"), (status, at));
        Assert.DoesNotContain("<p>Tea!</p>", body);
        Assert.Contains("<input type=\"hidden\" name=\"post\" value=\"82\">", (await anna.Get("/mod/log")).Item2);
        (status, body, at) = await anna.Post("/mod/post", ("post", "82"), ("action", "restore"));
        Assert.Equal((HttpStatusCode.OK, "/topic?id=32"), (status, at));
        Assert.Contains("<p>Tea!</p>", body);
        Assert.Contains("<td class=\"count\">32 topics<br>80 posts</td>", (await anna.Get("/")).Item2);

        // Anna bans Bob for a day: he is signed out, and may not sign in, told until when and why, until she lifts it. No
        // one but a moderator bans, and no one an administrator.
        Assert.Equal(HttpStatusCode.NotFound, (await anna.Get("/mod/ban?member=2")).Item1);
        Assert.Equal(HttpStatusCode.Forbidden, (await bob.Get($"/mod/ban?member={annaId}")).Item1);
        Assert.Contains("Bob is not banned.", (await anna.Get($"/mod/ban?member={bobId}")).Item2);
        (status, body, at) = await anna.Post($"/mod/ban?member={bobId}", ("length", "day"), ("reason", "Too much tea."), ("action", "ban"));
        Assert.True(status == HttpStatusCode.OK, body);
        Assert.Contains("Bob is banned until ", body);
        Assert.Contains(">Sign in</a>", (await bob.Get("/")).Item2);
        (status, body, _) = await bob.Post("/account/sign-in", ("name", "Bob"), ("password", "new-password"));
        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Contains("This account is banned until ", body);
        Assert.Contains("The reason given: Too much tea.", body);
        (_, body, _) = await anna.Post($"/mod/ban?member={bobId}", ("action", "lift"));
        Assert.Contains("Bob is not banned.", body);
        (status, body, at) = await bob.Post("/account/sign-in", ("name", "Bob"), ("password", "new-password"));
        Assert.Equal((HttpStatusCode.OK, "/"), (status, at));
        Assert.Contains(">Bob</a>", body);

        // The moderation log: each of Anna's actions, the latest first.
        (_, body) = await anna.Get("/mod/log");
        var actions = Regex.Matches(body, "<td>(Locked|Pinned|Unlocked|Edited a post|Moved|Took a topic off-line|Brought a topic back on-line|"
                                          + "Deleted a post|Restored a post|Banned|Lifted the ban of|Resolved a report)</td>")
            .Select(m => m.Groups[1].Value).Reverse().ToArray();
        Assert.Equal(["Resolved a report", "Locked", "Pinned", "Unlocked", "Edited a post", "Moved", "Moved", "Took a topic off-line",
                      "Brought a topic back on-line", "Deleted a post", "Restored a post", "Banned", "Lifted the ban of"], actions);
        Assert.Contains("from Welcome", body);
        Assert.Contains("from Staff", body);
    }

    /// <summary>
    /// A topic started pinned and locked, as an announcement is, by Anna, an administrator, who moderates every board: the
    /// boxes kept by a preview, the topic first on its board, tagged so, taking no replies but its moderators', each logged
    /// as hers. Bob, a member, is offered no boxes, and what he ticks anyway is ignored. Last, since it adds topics.
    /// </summary>
    private static async Task AnnouncementAsync(Browser anna, Browser bob)
    {
        var (_, body) = await bob.Get("/post/new?board=1");
        Assert.DoesNotContain("name=\"pinned\"", body);
        (_, body) = await anna.Get("/post/new?board=1");
        Assert.Contains("<input type=\"checkbox\" name=\"pinned\" value=\"1\"> Pinned: listed first on its board", body);
        Assert.Contains("<input type=\"checkbox\" name=\"locked\" value=\"1\"> Locked: only its moderators may reply", body);
        (_, body, _) = await anna.Post("/post/new?board=1", ("title", "Read me first"), ("body", "The rules."), ("pinned", "1"),
            ("action", "preview"));
        Assert.Contains("name=\"pinned\" value=\"1\" checked>", body);
        Assert.Contains("name=\"locked\" value=\"1\">", body);

        var (status, topic, at) = await anna.Post("/post/new?board=1", ("title", "Read me first"), ("body", "The rules."),
            ("pinned", "1"), ("locked", "1"), ("action", "post"));
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.StartsWith("/topic?id=", at);
        Assert.Contains("This topic is locked: it takes no more replies.", topic);
        Assert.Contains("<button name=\"action\" value=\"unpin\" class=\"secondary\">Unpin</button>", topic);
        Assert.Contains("id=\"reply\"", topic);
        Assert.DoesNotContain("id=\"reply\"", (await bob.Get(at)).Item2);
        (_, body) = await bob.Get("/board?id=1");
        var first = body.IndexOf("<a class=\"topic\"", StringComparison.Ordinal);
        Assert.Equal(first, body.IndexOf($"<a class=\"topic\" href=\"{at}\">Read me first</a>", StringComparison.Ordinal));
        var row = body[body.LastIndexOf("<tr", first, StringComparison.Ordinal)..first];
        Assert.Contains("<tr class=\"pinned\">", row);
        Assert.Contains("<span class=\"tag\">Pinned</span>", row);
        Assert.Contains("<span class=\"tag\">Locked</span>", row);
        (_, body) = await anna.Get("/mod/log");
        Assert.Equal(["Locked", "Pinned"], Regex.Matches(body, "<td>(Locked|Pinned)</td>").Take(2).Select(m => m.Groups[1].Value));

        (status, topic, at) = await bob.Post("/post/new?board=1", ("title", "Mine first"), ("body", "Please."), ("pinned", "1"),
            ("locked", "1"), ("action", "post"));
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.DoesNotContain("This topic is locked", topic);
        Assert.Contains("id=\"reply\"", topic);
        (_, body) = await bob.Get("/board?id=1");
        var mine = body.IndexOf($"<a class=\"topic\" href=\"{at}\">Mine first</a>", StringComparison.Ordinal);
        Assert.True(mine > first, body);
        Assert.DoesNotContain("class=\"tag\"", body[body.LastIndexOf("<tr", mine, StringComparison.Ordinal)..mine]);
    }

    /// <summary>
    /// A board made for members alone by Anna, an administrator, who moderates every board: a guest no longer sees it, on
    /// the front page or by its address, Bob, a member, still does, tagged so, and the board's permissions say so; logged
    /// as hers; then opened to guests again. Bob, who moderates no board, is offered no board's tools, and refused them.
    /// </summary>
    private static async Task MembersOnlyBoardAsync(string address, Browser anna, Browser bob)
    {
        using var guest = new Browser(address);
        var welcome = "<a class=\"board\" href=\"/board?id=1\">Welcome</a>";
        Assert.Contains(welcome, (await guest.Get("/")).Item2);
        Assert.DoesNotContain("/mod/board", (await bob.Get("/board?id=1")).Item2);
        Assert.Equal(HttpStatusCode.Forbidden, (await bob.Post("/mod/board", ("board", "1"), ("action", "membersOnly"))).Item1);
        Assert.Contains(welcome, (await guest.Get("/")).Item2);

        var (_, body) = await anna.Get("/board?id=1");
        Assert.Contains("<summary>Moderate this board</summary>", body);
        Assert.Contains("<button name=\"action\" value=\"membersOnly\" class=\"secondary\">Make it members only</button>", body);
        var (status, board, at) = await anna.Post("/mod/board", ("board", "1"), ("action", "membersOnly"));
        Assert.Equal((HttpStatusCode.OK, "/board?id=1"), (status, at));
        Assert.Contains("<h1>Welcome <span class=\"tag\">Members only</span></h1>", board);
        Assert.Contains("<button name=\"action\" value=\"openToGuests\" class=\"secondary\">Open it to guests</button>", board);
        Assert.DoesNotContain(welcome, (await guest.Get("/")).Item2);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.Get("/board?id=1")).Item1);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.Get("/topic?id=2")).Item1);
        Assert.Contains(welcome, (await bob.Get("/")).Item2);
        Assert.Contains("<h1>Welcome <span class=\"tag\">Members only</span></h1>", (await bob.Get("/board?id=1")).Item2);
        (_, body) = await anna.Get("/mod/log");
        Assert.Contains("<td>Made a board members only</td>", body);

        (status, board, at) = await anna.Post("/mod/board", ("board", "1"), ("action", "openToGuests"));
        Assert.Equal((HttpStatusCode.OK, "/board?id=1"), (status, at));
        Assert.Contains("<h1>Welcome</h1>", board);
        Assert.Contains(welcome, (await guest.Get("/")).Item2);
        Assert.Equal(HttpStatusCode.OK, (await guest.Get("/topic?id=2")).Item1);
        Assert.Contains("<td>Opened a board to guests</td>", (await anna.Get("/mod/log")).Item2);
    }

    /// <summary>
    /// A board taken off-line by Anna, an administrator: a guest and Bob, a member who moderates no board, see it nowhere,
    /// nor its topics; Anna sees it, tagged so; logged as hers; then brought back on-line. Bob is offered no board's tools.
    /// </summary>
    private static async Task BoardOffLineAsync(string address, Browser anna, Browser bob)
    {
        using var guest = new Browser(address);
        var welcome = "<a class=\"board\" href=\"/board?id=1\">Welcome</a>";
        Assert.DoesNotContain("value=\"takeOffline\"", (await bob.Get("/board?id=1")).Item2);
        var (_, body) = await anna.Get("/board?id=1");
        Assert.Contains("<button name=\"action\" value=\"takeOffline\" class=\"secondary\">Take off-line</button>", body);

        var (status, board, at) = await anna.Post("/mod/board", ("board", "1"), ("action", "takeOffline"));
        Assert.Equal((HttpStatusCode.OK, "/board?id=1"), (status, at));
        Assert.Contains("<h1>Welcome <span class=\"tag\">Off-line</span></h1>", board);
        Assert.Contains("<button name=\"action\" value=\"bringOnline\" class=\"secondary\">Bring back on-line</button>", board);
        var home = (await anna.Get("/")).Item2;
        Assert.Contains(welcome, home);
        Assert.Contains("<span class=\"tag\">Off-line</span>", home);
        foreach (var reader in new[] { guest, bob })
        {
            Assert.DoesNotContain(welcome, (await reader.Get("/")).Item2);
            Assert.Equal(HttpStatusCode.NotFound, (await reader.Get("/board?id=1")).Item1);
            Assert.Equal(HttpStatusCode.NotFound, (await reader.Get("/topic?id=2")).Item1);
        }
        Assert.Contains("<td>Took a board off-line</td>", (await anna.Get("/mod/log")).Item2);

        (status, board, at) = await anna.Post("/mod/board", ("board", "1"), ("action", "bringOnline"));
        Assert.Equal((HttpStatusCode.OK, "/board?id=1"), (status, at));
        Assert.Contains("<h1>Welcome</h1>", board);
        Assert.Contains(welcome, (await guest.Get("/")).Item2);
        Assert.Equal(HttpStatusCode.OK, (await bob.Get("/topic?id=2")).Item1);
        Assert.Contains("<td>Brought a board back on-line</td>", (await anna.Get("/mod/log")).Item2);
    }

    /// <summary>
    /// Mail an administrator writes, Anna: to Bob, by his name from his page in the administration, and to an address no
    /// member has, each mailed on their own, from the forum's address, replies to Anna's own where she chooses, and logged;
    /// a name no member has refused, and nothing sent; a mail without a recipient, a subject or a text refused. A guest
    /// sent to sign in, and Bob refused. Then every mail the forum has sent, listed in "Mail sent".
    /// </summary>
    private static async Task AdministratorsMailAsync(string address, SmtpTestServer smtp, Browser anna, Browser bob, string bobId)
    {
        using (var guest = new Browser(address))
        {
            Assert.Equal("/account/sign-in?back=/admin/mail", (await guest.Visit("/admin/mail")).Item3);
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await bob.Get("/admin/mail")).Item1);
        Assert.Contains("<a href=\"/admin/mail\">Send mail</a>", (await anna.Get("/admin")).Item2);
        Assert.Contains("<a href=\"/admin/mail?to=Bob\">Mail them</a>", (await anna.Get($"/admin/member?id={bobId}")).Item2);
        var (status, body) = await anna.Get("/admin/mail?to=Bob");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("<input name=\"to\" value=\"Bob\"", body);
        Assert.Contains("It comes from Tea Talk &lt;tea@example.com&gt;", body);
        Assert.Contains("Replies come to my address, anna@example.com", body);

        var mails = smtp.Messages.Count;
        (status, body, _) = await anna.Post("/admin/mail", ("to", ""), ("subject", " "), ("text", ""));
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("Name at least one recipient.", body);
        Assert.Contains("A mail needs a subject.", body);
        Assert.Contains("A mail needs some text.", body);
        (status, body, _) = await anna.Post("/admin/mail", ("to", "Bob, nobody here"), ("subject", "Tea on Friday"), ("text", "Hello."));
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("These are neither an address nor a member&#39;s name: nobody here.", body);
        Assert.Contains("<input name=\"to\" value=\"Bob, nobody here\"", body);
        Assert.Equal(mails, smtp.Messages.Count);

        string Mail(int message) => smtp.Messages[message].Replace("=\r\n", "").Replace("=3D", "=");
        (status, body, var at) = await anna.Post("/admin/mail", ("to", "Bob; friend@example.org"), ("subject", "Tea on Friday"),
            ("text", "Hello,\r\nTea at five on Friday."), ("replyToMe", "1"));
        Assert.Equal((HttpStatusCode.OK, "/admin/mail?sent=2"), (status, at));
        Assert.Contains("Sent to 2 recipients.", body);
        Assert.Equal(mails + 2, smtp.Messages.Count);
        var toBob = Mail(mails);
        Assert.True(toBob.Contains("To: bob@example.com", StringComparison.Ordinal), toBob);
        Assert.Contains("Subject: Tea on Friday", toBob);
        Assert.Contains("<tea@example.com>", toBob);
        Assert.Contains("Reply-To: anna@example.com", toBob);
        Assert.Contains("Tea at five on Friday.", toBob);
        Assert.DoesNotContain("friend@example.org", toBob);
        var toFriend = Mail(mails + 1);
        Assert.Contains("To: friend@example.org", toFriend);
        Assert.DoesNotContain("bob@example.com", toFriend);
        (status, body, at) = await anna.Post("/admin/mail", ("to", "friend@example.org"), ("subject", "Again"), ("text", "No replies, please."));
        Assert.Equal((HttpStatusCode.OK, "/admin/mail?sent=1"), (status, at));
        Assert.Contains("Sent to 1 recipient.", body);
        Assert.DoesNotContain("Reply-To:", Mail(mails + 2));

        var log = (await anna.Get("/mod/log")).Item2;
        Assert.Contains("<td>Sent mail</td>", log);
        Assert.Contains(">Bob</a>", log);
        Assert.Contains("Tea on Friday", log);
        Assert.DoesNotContain("friend@example.org", log);

        // Every mail the forum has sent, listed in "Mail sent", the latest first: Anna's, and before them the mail of Bob's
        // sign-up, his reset password and the replies he watched. A guest sent to sign in, and Bob refused.
        using (var guest = new Browser(address))
        {
            Assert.Equal("/account/sign-in?back=/admin/sent", (await guest.Visit("/admin/sent")).Item3);
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await bob.Get("/admin/sent")).Item1);
        Assert.Contains("<a href=\"/admin/sent\">Mail sent</a>", (await anna.Get("/admin")).Item2);
        (status, body) = await anna.Get("/admin/sent");
        Assert.Equal(HttpStatusCode.OK, status);
        var again = body.IndexOf("<td>Again</td>", StringComparison.Ordinal);
        Assert.True(again >= 0 && body.IndexOf("<td>Tea on Friday</td>", StringComparison.Ordinal) > again, body);
        Assert.Contains($"<a href=\"/admin/member?id={bobId}\">Bob</a>", body);
        Assert.Contains("friend@example.org", body);
        Assert.Contains("<td>Written by Anna</td>", body);
        Assert.Contains("<td>Confirming an address</td>", body);
        Assert.Contains("<td>Resetting a password</td>", body);
        Assert.Contains("<td>A reply to a watched topic</td>", body);
        Assert.Equal(smtp.Messages.Count, Regex.Count(body, "<td>Sent</td>"));
    }

    /// <summary>
    /// Signing up with a member's address, Anna's, under a new name: answered as a new member is, so that the page tells
    /// nobody whose the address is, Anna mailed instead, with links to sign in and to choose a new password, and no account
    /// made. Last, since it mails.
    /// </summary>
    private static async Task SignUpAgainAsync(string address, SmtpTestServer smtp, Browser anna)
    {
        using var guest = new Browser(address);
        var mails = smtp.Messages.Count;
        var (status, body, _) = await guest.Post("/account/sign-up", ("name", "Newcomer"), ("email", "ANNA@example.com"),
            ("password", "newcomers-password"), ("passwordAgain", "newcomers-password"));
        Assert.True(status == HttpStatusCode.OK, body);
        Assert.Contains("We sent a link to ANNA@example.com.", body);
        Assert.DoesNotContain("has an account", body);
        Assert.Equal(mails + 1, smtp.Messages.Count);
        var mail = smtp.Messages[mails].Replace("=\r\n", "").Replace("=3D", "=");
        Assert.True(mail.Contains("Subject: You have an account on Tea Talk already", StringComparison.Ordinal), mail);
        Assert.Contains("To: anna@example.com", mail);
        Assert.Contains("/account/sign-in", mail);
        Assert.Contains("/account/forgot", mail);
        Assert.DoesNotContain("token=", mail);
        Assert.DoesNotContain(">Newcomer</a>", (await anna.Get("/members")).Item2);
        (_, body, _) = await guest.Post("/account/sign-in", ("name", "Newcomer"), ("password", "newcomers-password"));
        Assert.DoesNotContain("Newcomer</a>", body);
    }

    /// <summary>
    /// Administration, as Anna, an administrator, uses it: the forum's settings, a time zone it does not know refused; a
    /// category and a board in it made, its groups' permissions changed, and both removed, a board with topics not; a group
    /// made and removed, the forum's own not; Bob made a moderator and back, Anna never taking herself out of the
    /// administrators; and a newcomer's address confirmed. A guest sent to sign in, and Bob refused.
    /// </summary>
    private static async Task AdministrationAsync(string address, Browser anna, Browser bob, string annaId, string bobId)
    {
        using (var guest = new Browser(address))
        {
            Assert.Equal("/account/sign-in?back=/admin/settings", (await guest.Visit("/admin/settings")).Item3);
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await bob.Get("/admin")).Item1);
        Assert.DoesNotContain(">Administration</a>", (await bob.Get("/")).Item2);
        var (status, body) = await anna.Get("/admin");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("<a href=\"/admin\">Administration</a>", body);

        // The settings: the forum renamed, its accent red, ten topics a page.
        var colors = new Dictionary<string, string> { ["accent"] = "#AA0000", ["accentText"] = "#ffffff", ["background"] = "#f6f7f9",
            ["surface"] = "#ffffff", ["text"] = "#1d232a", ["muted"] = "#5c6670", ["border"] = "#d9dee3" };
        (string, string)[] Settings(string zone) => [("name", "Tea Talk"), ("description", "About tea."), ("language", "en"), ("timeZone", zone),
            ("topicsPerPage", "10"), ("postsPerPage", "20"), ("signUp", "1"), ("confirmEmail", "1"), ("mailFrom", "Tea Talk <tea@example.com>"),
            ("address", ""), ("avatarSize", "256"), ("attachmentSize", "2048"), ("attachments", "5"), .. colors.Select(c => ("color." + c.Key, c.Value))];
        (status, body, _) = await anna.Post("/admin/settings", Settings("Mars/Olympus"));
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("That is not a time zone this server knows.", body);
        (status, body, var at) = await anna.Post("/admin/settings", Settings("Europe/Warsaw"));
        Assert.Equal((HttpStatusCode.OK, "/admin/settings?saved=1"), (status, at));
        Assert.Contains("Saved.", body);
        var home = (await bob.Get("/")).Item2;
        Assert.Contains("<title>Boards · Tea Talk</title>", home);
        Assert.Contains("--accent: #aa0000;", home);
        Assert.Contains("<a href=\"/board?id=1&amp;page=4\">4</a>", (await bob.Get("/board?id=1")).Item2);

        // A category, and a board in it, which guests see by default until its permissions say otherwise; then both removed.
        (status, body, at) = await anna.Post("/admin/boards", ("name", "Off topic"), ("action", "addCategory"));
        Assert.Equal((HttpStatusCode.OK, "/admin/boards"), (status, at));
        (status, body, at) = await anna.Post("/admin/boards", ("category", "2"), ("name", "Tea"), ("description", "All about tea."), ("action", "addBoard"));
        Assert.Equal((HttpStatusCode.OK, "/admin/board?id=3"), (status, at));
        using (var guest = new Browser(address))
        {
            var seen = (await guest.Get("/")).Item2;
            Assert.Contains("<h2>Off topic</h2>", seen);
            Assert.Contains("<a class=\"board\" href=\"/board?id=3\">Tea</a>", seen);
            (status, body, at) = await anna.Post("/admin/board?id=3", ("p.2.see", "1"), ("p.2.read", "1"), ("p.2.start", "1"), ("p.2.reply", "1"),
                ("p.3.see", "1"), ("p.3.read", "1"), ("p.3.moderate", "1"), ("action", "permissions"));
            Assert.Equal((HttpStatusCode.OK, "/admin/board?id=3&saved=1"), (status, at));
            Assert.DoesNotContain("Off topic", (await guest.Get("/")).Item2);
        }
        Assert.Contains("<a class=\"board\" href=\"/board?id=3\">Tea</a>", (await bob.Get("/")).Item2);
        (status, body, _) = await anna.Post("/admin/board?id=1", ("action", "remove"));
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("Only a board that has never had a topic can be removed.", body);
        (status, _, at) = await anna.Post("/admin/board?id=3", ("action", "remove"));
        Assert.Equal((HttpStatusCode.OK, "/admin/boards"), (status, at));
        (status, _, at) = await anna.Post("/admin/boards", ("id", "2"), ("action", "removeCategory"));
        Assert.Equal((HttpStatusCode.OK, "/admin/boards"), (status, at));
        Assert.DoesNotContain("Off topic", (await bob.Get("/")).Item2);

        // A group made and removed; the forum's own stay.
        (status, body, at) = await anna.Post("/admin/groups", ("name", "Tea tasters"), ("action", "add"));
        Assert.Equal((HttpStatusCode.OK, "/admin/groups"), (status, at));
        var tasters = Regex.Match(body, "name=\"id\" value=\"(\\d+)\">\\s*<input name=\"name\" value=\"Tea tasters\"").Groups[1].Value;
        Assert.NotEqual("", tasters);
        (status, body, _) = await anna.Post("/admin/groups", ("id", "2"), ("action", "remove"));
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("The forum&#39;s own groups cannot be removed.", body);
        (status, body, at) = await anna.Post("/admin/groups", ("id", tasters), ("action", "remove"));
        Assert.Equal((HttpStatusCode.OK, "/admin/groups"), (status, at));
        Assert.DoesNotContain("Tea tasters", body);

        // Bob made a moderator, which gives him the moderators' pages, and back; Anna never takes herself out of the
        // administrators.
        Assert.Equal(HttpStatusCode.NotFound, (await anna.Get("/admin/member?id=2")).Item1);
        (status, _, at) = await anna.Post($"/admin/member?id={bobId}", ("g.2", "1"), ("g.3", "1"), ("action", "groups"));
        Assert.Equal((HttpStatusCode.OK, $"/admin/member?id={bobId}&saved=1"), (status, at));
        Assert.Contains("<a href=\"/mod/reports\">Moderation</a>", (await bob.Get("/")).Item2);
        Assert.Equal(HttpStatusCode.OK, (await bob.Get("/mod/reports")).Item1);
        await anna.Post($"/admin/member?id={bobId}", ("g.2", "1"), ("action", "groups"));
        Assert.Equal(HttpStatusCode.Forbidden, (await bob.Get("/mod/reports")).Item1);
        (status, body, _) = await anna.Post($"/admin/member?id={annaId}", ("g.2", "1"), ("action", "groups"));
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("You cannot take yourself out of the administrators&#39; group.", body);

        // A newcomer, Carol, whose mail never came: Anna confirms her address, and Carol signs in.
        using var carol = new Browser(address);
        (_, body, _) = await carol.Post("/account/sign-up", ("name", "Carol"), ("email", "carol@example.com"), ("password", "carols-password"),
            ("passwordAgain", "carols-password"));
        Assert.Contains("We sent a link to carol@example.com.", body);
        var adminMembers = (await anna.Get("/admin/members")).Item2;
        Assert.Contains(">Carol</a> <span class=\"tag\">Unconfirmed</span>", adminMembers);
        var carolId = MemberId(adminMembers, "Carol");
        (status, _, at) = await anna.Post($"/admin/member?id={carolId}", ("action", "confirm"));
        Assert.Equal((HttpStatusCode.OK, $"/admin/member?id={carolId}&saved=1"), (status, at));
        (status, body, at) = await carol.Post("/account/sign-in", ("name", "Carol"), ("password", "carols-password"));
        Assert.Equal((HttpStatusCode.OK, "/"), (status, at));
        Assert.Contains(">Carol</a>", body);
    }

    /// <summary>
    /// Private messages: Bob writes to Anna and Carol, a name no member has refused, and himself alone; each finds the
    /// conversation new until they read it; Anna replies; Carol leaves it, and reads it no more. A guest is sent to sign in,
    /// and no one reads a conversation they are not in.
    /// </summary>
    private static async Task MessagesAsync(string address, Browser anna, Browser bob, string annaId)
    {
        using (var guest = new Browser(address))
        {
            Assert.Equal("/account/sign-in?back=/messages", (await guest.Visit("/messages")).Item3);
        }
        Assert.Contains("<a href=\"/messages/new?to=Anna\">Send a private message</a>", (await bob.Get($"/members/member?id={annaId}")).Item2);
        var (status, body, at) = await bob.Post("/messages/new", ("to", "Anna, Nobody"), ("subject", "Tea party"), ("body", "Come at **five**."), ("action", "post"));
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("No member has these names: Nobody.", body);
        (_, body, _) = await bob.Post("/messages/new", ("to", "Bob"), ("subject", "Tea party"), ("body", "Come at **five**."), ("action", "post"));
        Assert.Contains("Name at least one other member.", body);
        (status, body, at) = await bob.Post("/messages/new", ("to", "anna, CAROL"), ("subject", "Tea party"), ("body", "Come at **five**."), ("action", "post"));
        Assert.Equal((HttpStatusCode.OK, "/messages/conversation?id=1"), (status, at));
        Assert.Contains("In this conversation: Anna, Bob, Carol", body);
        Assert.Contains("<div class=\"body\"><p>Come at <strong>five</strong>.</p>\n</div>", body);

        // Anna finds it new, reads it, and replies; then it is new to Bob once, and to Carol twice.
        Assert.Contains("<a href=\"/messages\">Private (1)</a>", (await anna.Get("/")).Item2);
        (_, body) = await anna.Get("/messages");
        Assert.Contains("<span class=\"tag new\">1 new</span>", body);
        Assert.Contains(">Tea party</a>", body);
        await anna.Get("/messages/conversation?id=1");
        Assert.Contains("<a href=\"/messages\">Private</a>", (await anna.Get("/")).Item2);
        (status, body, at) = await anna.Post("/messages/conversation?id=1", ("body", "Five it is."), ("action", "post"));
        Assert.Equal((HttpStatusCode.OK, "/messages/conversation?id=1"), (status, at));
        Assert.Contains("<p>Five it is.</p>", body);
        Assert.Contains("<a href=\"/messages\">Private (1)</a>", (await bob.Get("/")).Item2);
        using var carol = new Browser(address);
        (_, body, _) = await carol.Post("/account/sign-in", ("name", "Carol"), ("password", "carols-password"));
        Assert.Contains("<a href=\"/messages\">Private (2)</a>", body);

        // Carol leaves: the conversation is no longer hers, but still Anna's and Bob's. No one reads one they are not in.
        (status, body, at) = await carol.Post("/messages/conversation?id=1", ("action", "leave"));
        Assert.Equal((HttpStatusCode.OK, "/messages"), (status, at));
        Assert.Contains("You have no private messages yet.", body);
        Assert.Equal(HttpStatusCode.NotFound, (await carol.Get("/messages/conversation?id=1")).Item1);
        Assert.Contains("In this conversation: Anna, Bob</p>", (await bob.Get("/messages/conversation?id=1")).Item2);
        Assert.Equal(HttpStatusCode.NotFound, (await bob.Get("/messages/conversation?id=99")).Item1);
    }

    /// <summary>
    /// The search, of the posts the walks before it wrote and of the forum's first, which <c>setup.wlg</c> indexed: by
    /// every word given, in titles too, on a board and by an author, never a deleted post's or topic's; words too short and
    /// an author no member is refused.
    /// </summary>
    private static async Task SearchAsync(string address, Browser bob)
    {
        using var guest = new Browser(address);
        var (status, body) = await guest.Get("/search?q=coffee");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("<p class=\"note\">2 posts</p>", body);
        var anna = body.IndexOf("href=\"/topic?id=32#post-77\"", StringComparison.Ordinal);
        Assert.True(anna > 0 && anna < body.IndexOf("href=\"/topic?id=32#post-76\"", StringComparison.Ordinal), body);
        Assert.Contains("<p>&gt; **Bob** wrote: &gt; Tea Coffee, *always*.</p>", body);
        Assert.Contains("<p class=\"note\">1 post</p>", (await guest.Get("/search?q=coffee&author=Anna")).Item2);
        Assert.Contains("<p class=\"note\">1 post</p>", (await guest.Get("/search?q=Tea+ALWAYS")).Item2);
        Assert.Contains("<p class=\"note\">1 post</p>", (await guest.Get("/search?q=welcome")).Item2);
        Assert.Contains("No post has all of those words.", (await guest.Get("/search?q=gone")).Item2);
        Assert.Contains("No post has all of those words.", (await guest.Get("/search?q=alone")).Item2);
        (status, body) = await guest.Get("/search?q=x");
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("Give a word of two letters or more.", body);
        (status, body) = await guest.Get("/search?q=tea&author=Nobody");
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("No member has that name.", body);
        Assert.Contains("<p class=\"note\">4 posts</p>", (await bob.Get("/search?q=tea&board=1")).Item2);
        Assert.Contains("<a href=\"/search\">Search</a>", (await bob.Get("/")).Item2);
    }

    /// <summary>
    /// Members' files (<c>Documents/weblingo-forum.md</c>, section 6, part 8): Bob's avatar, a program named as a picture
    /// refused, then a picture, shown on his page and his posts, sent back with its tag, a second replacing it, its file
    /// with it; a new topic's attachments, a picture shown and a document saved under its name, read by a guest where they
    /// may read the board, too many, and a program, refused, an edit removing one, its file with it, and adding another;
    /// a staff topic's attachment, which a guest cannot tell from none, read by a member; the forum's logo, uploaded by its
    /// administrator, in every page's header, and removed; and Bob's avatar removed.
    /// </summary>
    private static async Task FilesAsync(string address, string copy, Browser anna, Browser bob, string annaId, string bobId)
    {
        var uploads = Path.Combine(copy, "data", "uploads");
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0x0D, 0x49, 0x48, 0x44, 0x52];
        var pdf = Encoding.ASCII.GetBytes("%PDF-1.7\n%tea\n");
        byte[] program = [0x4D, 0x5A, 0x90, 0, 3, 0, 0, 0];
        using var guest = new Browser(address);

        var (status, body, at) = await bob.PostFiles("/account/profile", [("action", "avatar")], ("avatar", "me.png", program));
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("That is not a PNG, JPEG, GIF or WebP picture.", body);
        (status, body, at) = await bob.PostFiles("/account/profile", [("action", "avatar")], ("avatar", "me.png", png));
        Assert.Equal((HttpStatusCode.OK, "/account/profile?saved=avatar"), (status, at));
        Assert.Contains("Your avatar is saved.", body);
        Assert.Single(Directory.GetFiles(uploads));
        Assert.Equal(HttpStatusCode.NotFound, (await guest.Get("/avatar?id=2")).Item1);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.Get("/avatar?id=not-a-guid")).Item1);
        var avatar = await guest.Client.GetAsync($"/avatar?id={bobId}");
        Assert.Equal((HttpStatusCode.OK, "image/png"), (avatar.StatusCode, avatar.Content.Headers.ContentType?.MediaType));
        Assert.Equal(png, await avatar.Content.ReadAsByteArrayAsync());
        Assert.False(avatar.Content.Headers.Contains("Content-Disposition"));
        using (var again = new HttpRequestMessage(HttpMethod.Get, $"/avatar?id={bobId}"))
        {
            again.Headers.TryAddWithoutValidation("If-None-Match", avatar.Headers.ETag!.Tag);
            Assert.Equal(HttpStatusCode.NotModified, (await guest.Client.SendAsync(again)).StatusCode);
        }
        Assert.Contains($"<img class=\"avatar large\" src=\"/avatar?id={bobId}&amp;v=", (await bob.Get($"/members/member?id={bobId}")).Item2);
        Assert.Contains($"<img class=\"avatar\" src=\"/avatar?id={bobId}&amp;v=", (await guest.Get("/topic?id=32")).Item2);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.Get($"/avatar?id={annaId}")).Item1);
        await bob.PostFiles("/account/profile", [("action", "avatar")], ("avatar", "me2.png", png));
        Assert.Single(Directory.GetFiles(uploads));

        (status, body, at) = await bob.PostFiles("/post/new?board=1", [("title", "Pictures of tea"), ("body", "See them."), ("action", "post")],
            ("files", "pot.png", png), ("files", "Herbata \u017c\u00f3\u0142ta.pdf", pdf));
        Assert.True(status == HttpStatusCode.OK && at.StartsWith("/topic?id=", StringComparison.Ordinal), at + "\n" + body);
        var pictures = at;
        var ids = Regex.Matches(body, "href=\"/attachment\\?id=(\\d+)\"").Select(m => m.Groups[1].Value).Distinct().ToArray();
        Assert.Equal(2, ids.Length);
        Assert.Contains($"<img src=\"/attachment?id={ids[0]}\" alt=\"pot.png\" loading=\"lazy\">", body);
        Assert.Contains("Herbata \u017c\u00f3\u0142ta.pdf</a> <span class=\"note\">14 B</span>", body);
        var picture = await guest.Client.GetAsync($"/attachment?id={ids[0]}");
        Assert.Equal((HttpStatusCode.OK, "image/png"), (picture.StatusCode, picture.Content.Headers.ContentType?.MediaType));
        Assert.True(picture.Headers.CacheControl is { Private: true, NoCache: true }, picture.Headers.CacheControl?.ToString());
        Assert.False(picture.Content.Headers.Contains("Content-Disposition"));
        var document = await guest.Client.GetAsync($"/attachment?id={ids[1]}");
        Assert.Equal(pdf, await document.Content.ReadAsByteArrayAsync());
        Assert.Equal("attachment; filename=\"Herbata ___ta.pdf\"; filename*=UTF-8''Herbata%20%C5%BC%C3%B3%C5%82ta.pdf",
            string.Join(", ", document.Content.Headers.GetValues("Content-Disposition")));
        Assert.Equal(3, Directory.GetFiles(uploads).Length);

        (status, body, _) = await bob.PostFiles("/post/new?board=1", [("title", "Many"), ("body", "Six of them."), ("action", "post")],
            [.. Enumerable.Range(1, 6).Select(i => ("files", $"{i}.png", png))]);
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("That is more files than a post may have.", body);
        (status, body, _) = await bob.PostFiles("/post/new?board=1", [("title", "A program"), ("body", "Run it."), ("action", "post")],
            ("files", "tea.png", program));
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("The forum takes pictures, PDF documents, ZIP archives and text, not files of other kinds.", body);
        Assert.Equal(3, Directory.GetFiles(uploads).Length);

        var post = Regex.Match((await bob.Get(pictures)).Item2, "href=\"/post/edit\\?id=(\\d+)\"").Groups[1].Value;
        Assert.Contains($"name=\"remove.{ids[1]}\"", (await bob.Get($"/post/edit?id={post}")).Item2);
        (status, body, at) = await bob.PostFiles($"/post/edit?id={post}",
            [("title", "Pictures of tea"), ("body", "See them, and read this."), ("action", "post"), ($"remove.{ids[1]}", "1")],
            ("files", "notes.txt", Encoding.UTF8.GetBytes("Steep for 3 minutes.\n")));
        Assert.True(status == HttpStatusCode.OK && at.StartsWith(pictures, StringComparison.Ordinal), at + "\n" + body);
        Assert.Contains("notes.txt</a>", body);
        Assert.DoesNotContain("Herbata", body);
        // SQLite gives a new row the id after the largest, which may be the one removed: the document is not sent again.
        Assert.NotEqual(pdf, await (await guest.Client.GetAsync($"/attachment?id={ids[1]}")).Content.ReadAsByteArrayAsync());
        Assert.Equal(HttpStatusCode.OK, (await guest.Get($"/attachment?id={ids[0]}")).Item1);
        Assert.Equal(3, Directory.GetFiles(uploads).Length);

        (status, body, at) = await anna.PostFiles("/post/new?board=2", [("title", "Rota"), ("body", "Attached."), ("action", "post")],
            ("files", "rota.txt", Encoding.UTF8.GetBytes("Monday: Anna\n")));
        Assert.True(status == HttpStatusCode.OK && at.StartsWith("/topic?id=", StringComparison.Ordinal), at + "\n" + body);
        var staff = Regex.Match(body, "href=\"/attachment\\?id=(\\d+)\"").Groups[1].Value;
        Assert.Equal(HttpStatusCode.NotFound, (await guest.Get($"/attachment?id={staff}")).Item1);
        var rota = await bob.Client.GetAsync($"/attachment?id={staff}");
        Assert.Equal((HttpStatusCode.OK, "text/plain; charset=utf-8", "Monday: Anna\n"),
            (rota.StatusCode, rota.Content.Headers.ContentType?.ToString(), await rota.Content.ReadAsStringAsync()));
        Assert.Equal("attachment; filename=\"rota.txt\"", string.Join(", ", rota.Content.Headers.GetValues("Content-Disposition")));

        (status, body, at) = await anna.PostFiles("/admin/settings", [("action", "logo")], ("logo", "logo.png", png));
        Assert.Equal((HttpStatusCode.OK, "/admin/settings?saved=1"), (status, at));
        Assert.Contains("<img class=\"logo\" src=\"/logo?v=", (await guest.Get("/")).Item2);
        Assert.Equal(png, await guest.Client.GetByteArrayAsync("/logo"));
        Assert.Equal(5, Directory.GetFiles(uploads).Length);
        await anna.Post("/admin/settings", ("action", "removeLogo"));
        Assert.DoesNotContain("class=\"logo\"", (await guest.Get("/")).Item2);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.Get("/logo")).Item1);

        await bob.Post("/account/profile", ("action", "removeAvatar"));
        Assert.Equal(HttpStatusCode.NotFound, (await guest.Get($"/avatar?id={bobId}")).Item1);
        Assert.DoesNotContain("class=\"avatar\"", (await guest.Get("/topic?id=32")).Item2);
        Assert.Equal(3, Directory.GetFiles(uploads).Length);
    }

    /// <summary>
    /// Upgrading an existing v9 SQLite forum database to v11 through <c>setup.wlg</c>: existing users, groups, topics,
    /// posts and uploaded avatars are preserved under new 22-character Base-62 GUID user ids, the v11 <c>drafts</c>
    /// table is added cleanly with a matching Base-62 <c>user_id</c> foreign key, legacy integer sessions are safely
    /// treated as signed out, and legacy integer member/avatar URLs return 404.
    /// </summary>
    [Fact]
    public async Task AV9DatabaseIsUpgradedToV10WithExistingData()
    {
        var copy = CopyForum();
        var forum = Path.Combine(copy, "WebLingoForum");
        try
        {
            var uploadsDir = Path.Combine(forum, "data", "uploads");
            Directory.CreateDirectory(uploadsDir);
            byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0x0D, 0x49, 0x48, 0x44, 0x52];
            File.WriteAllBytes(Path.Combine(uploadsDir, "b0b00000000000000000000000000001"), png);

            // Seed a genuine v9 database with Anna (1, admin) and Bob (2, member), topic, posts, avatar, and a legacy
            // database session holding integer user id 1.
            var databases = new Dictionary<string, string> { ["forum"] = "sqlite:../data/forum.db" };
            File.WriteAllText(Path.Combine(forum, "site", "wasp.config"), JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["base"] = "../../WebLingoForum.Base/site",
                ["databases"] = databases,
                ["files"] = new Dictionary<string, object> { ["write"] = new[] { "../data/uploads" } },
                ["sessions"] = new Dictionary<string, object> { ["store"] = "database", ["database"] = "forum", ["create"] = true }
            }));
            var legacySessionId = "0123456789abcdef0123456789abcdef";
            var seed = Path.Combine(forum, "setup", "seed-v9.wlg");
            File.WriteAllText(seed, $$"""
                import { Database } from "std:db";
                import { DateTime } from "std:datetime";
                import schema from "../../WebLingoForum.Base/site/lib/schema.wlg";
                import users from "../../WebLingoForum.Base/site/lib/users.wlg";
                import permissions from "../../WebLingoForum.Base/site/lib/permissions.wlg";
                import search from "../../WebLingoForum.Base/site/lib/search.wlg";
                using (var db = await Database.open("forum")) {
                    foreach (var stmt in schema.create(db.provider, 9)) {
                        await db.execute(stmt);
                    }
                    await db.execute("INSERT INTO schema_version (version) VALUES (9)");
                    var now = DateTime.utc(2026, 12, 28, 12, 0);
                    var annaHash = await users.hash("correct-horse");
                    var bobHash = await users.hash("bobs-password");
                    await db.execute("INSERT INTO member_groups (id, name, kind) VALUES (1, 'Guests', 'guests'), (2, 'Members', 'members'), (3, 'Moderators', 'moderators'), (4, 'Administrators', 'administrators')");
                    await db.execute("INSERT INTO users (id, name, name_key, email, email_key, password_hash, created_at, confirmed_at, post_count) VALUES (1, 'Anna', 'anna', 'anna@example.com', 'anna@example.com', @ah, @now, @now, 1), (2, 'Bob', 'bob', 'bob@example.com', 'bob@example.com', @bh, @now, @now, 1)", { ah: annaHash, bh: bobHash, now: now });
                    await db.execute("INSERT INTO group_members (group_id, user_id) VALUES (2, 1), (4, 1), (2, 2)");
                    await db.execute("INSERT INTO categories (id, name, sort_order) VALUES (1, 'General', 1)");
                    await db.execute("INSERT INTO boards (id, category_id, name, description, sort_order, topic_count, post_count, last_post_id) VALUES (1, 1, 'Welcome', 'Legacy v9 board.', 1, 1, 2, 2)");
                    await permissions.giveDefaults(db, 1);
                    await db.execute("INSERT INTO topics (id, board_id, user_id, title, created_at, post_count, view_count, last_post_id, last_post_at, pinned, locked, deleted) VALUES (1, 1, 1, 'Legacy v9 topic', @now, 2, 3, 2, @now, 0, 0, 0)", { now: now });
                    await db.execute("INSERT INTO posts (id, topic_id, user_id, body, created_at, edited_at, edited_by, deleted) VALUES (1, 1, 1, 'From Anna in v9.', @now, NULL, NULL, 0), (2, 1, 2, 'Reply from Bob in v9.', @now, @now, 1, 0)", { now: now });
                    await db.execute("INSERT INTO uploads (id, user_id, kind, stored_name, type, name, size, created_at, post_id) VALUES (1, 2, 'avatar', 'b0b00000000000000000000000000001', 'image/png', 'bob.png', 16, @now, NULL)", { now: now });
                    await search.indexAll(db);
                    await db.execute("CREATE TABLE wasp_sessions (id TEXT NOT NULL PRIMARY KEY, data TEXT NOT NULL, used INTEGER NOT NULL, locked_until INTEGER NULL)");
                    await db.execute("CREATE INDEX wasp_sessions_used ON wasp_sessions (used)");
                    await db.execute("INSERT INTO wasp_sessions (id, data, used, locked_until) VALUES ('schema', '{\"schema\": 1}', 9223372036854775807, NULL)");
                    await db.execute("INSERT INTO wasp_sessions (id, data, used, locked_until) VALUES ('{{legacySessionId}}', '{\"user\":\"1\"}', 4102444800000, NULL)");
                }
                """);
            Assert.Equal((WebLingoCommandLine.Success, "", ""), Run("run", seed));

            var setup = Path.Combine(forum, "setup", "setup.wlg");
            var uploads = "uploads=" + uploadsDir;
            Assert.Equal((WebLingoCommandLine.Success, "Upgraded the forum's database 'forum' on sqlite from version 9 to 11.\n", ""),
                Run("run", setup, uploads));
            Assert.Equal((WebLingoCommandLine.Success, "The forum's database 'forum' is at version 11 already: nothing to do.\n", ""),
                Run("run", setup, uploads));

            var server = WebLingoWaspServer.Create(Path.Combine(forum, "site"), 0, new Dictionary<string, string>(), out var error, out _);
            Assert.True(server is not null, error);
            await server.StartAsync();
            try
            {
                var address = server.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();

                // A browser carrying the pre-upgrade integer session cookie is safely treated as signed out.
                using (var legacy = new HttpClient { BaseAddress = new Uri(address) })
                {
                    using var req = new HttpRequestMessage(HttpMethod.Get, "/");
                    req.Headers.Add("Cookie", $"WASPSESSIONID={legacySessionId}");
                    using var resp = await legacy.SendAsync(req);
                    var legacyBody = await resp.Content.ReadAsStringAsync();
                    Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
                    Assert.Contains(">Sign in</a>", legacyBody);
                    Assert.DoesNotContain(">Profile</a>", legacyBody);
                }

                using var anna = new Browser(address);
                var (status, body, at) = await anna.Post("/account/sign-in", ("name", "Anna"), ("password", "correct-horse"));
                Assert.Equal((HttpStatusCode.OK, "/"), (status, at));
                Assert.Contains("<a href=\"/admin\">Administration</a>", body);

                (_, var membersPage) = await anna.Get("/members");
                var annaId = MemberId(membersPage, "Anna");
                var bobId = MemberId(membersPage, "Bob");
                Assert.NotEqual(annaId, bobId);

                (_, var bobProfile) = await anna.Get($"/members/member?id={bobId}");
                Assert.Contains("<h1>Bob</h1>", bobProfile);
                Assert.Contains($"src=\"/avatar?id={bobId}&amp;v=1\"", bobProfile);

                (_, var bobAdmin) = await anna.Get($"/admin/member?id={bobId}");
                Assert.Contains("bob@example.com", bobAdmin);

                var avatarResp = await anna.Client.GetAsync($"/avatar?id={bobId}");
                Assert.Equal(HttpStatusCode.OK, avatarResp.StatusCode);
                Assert.Equal(png, await avatarResp.Content.ReadAsByteArrayAsync());

                (_, var topicPage) = await anna.Get("/topic?id=1");
                Assert.Contains("From Anna in v9.", topicPage);
                Assert.Contains("Reply from Bob in v9.", topicPage);
                Assert.Contains($"href=\"/members/member?id={annaId}\"", topicPage);
                Assert.Contains($"href=\"/members/member?id={bobId}\"", topicPage);

                // Legacy integer user ids return 404 after upgrade.
                Assert.Equal(HttpStatusCode.NotFound, (await anna.Get("/members/member?id=1")).Item1);
                Assert.Equal(HttpStatusCode.NotFound, (await anna.Get("/admin/member?id=2")).Item1);
                Assert.Equal(HttpStatusCode.NotFound, (await anna.Get("/avatar?id=2")).Item1);

                // Drafts work immediately after upgrading v9 -> v11 with the new Base-62 user id.
                (status, body, at) = await anna.Post("/post/reply?topic=1", ("body", "Post-upgrade draft."), ("action", "draft"));
                Assert.True(status == HttpStatusCode.OK && at.StartsWith("/drafts/edit?id=", StringComparison.Ordinal), at + "\n" + body);
                Assert.Contains("Drafts (1)</a>", body);
            }
            finally
            {
                await server.StopAsync();
            }
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(copy, recursive: true);
        }
    }

    /// <summary>
    /// Upgrading an existing v10 SQLite forum database (already using Base-62 GUID user ids) to v11 through
    /// <c>setup.wlg</c>: adds the <c>drafts</c> table without running <c>upgradeToV10</c>, preserves existing Base-62
    /// user ids and posts, and lets members save and post drafts immediately.
    /// </summary>
    [Fact]
    public async Task AV10DatabaseIsUpgradedToV11WithDrafts()
    {
        var copy = CopyForum();
        var forum = Path.Combine(copy, "WebLingoForum");
        try
        {
            var uploadsDir = Path.Combine(forum, "data", "uploads");
            Directory.CreateDirectory(uploadsDir);
            var seed = Path.Combine(forum, "setup", "seed-v10.wlg");
            File.WriteAllText(seed, """
                import { Database } from "std:db";
                import { DateTime } from "std:datetime";
                import schema from "../../WebLingoForum.Base/site/lib/schema.wlg";
                import users from "../../WebLingoForum.Base/site/lib/users.wlg";
                import permissions from "../../WebLingoForum.Base/site/lib/permissions.wlg";
                import search from "../../WebLingoForum.Base/site/lib/search.wlg";
                using (var db = await Database.open("forum")) {
                    foreach (var stmt in schema.create(db.provider, 10)) {
                        await db.execute(stmt);
                    }
                    await db.execute("INSERT INTO schema_version (version) VALUES (10)");
                    var now = DateTime.utc(2026, 12, 29, 10, 0);
                    await db.execute("INSERT INTO member_groups (id, name, kind) VALUES (1, 'Guests', 'guests'), (2, 'Members', 'members'), (3, 'Moderators', 'moderators'), (4, 'Administrators', 'administrators')");
                    var anna = await users.make(db, "Anna", "anna@example.com", await users.hash("correct-horse"), now, now);
                    await users.join(db, anna, "members");
                    await users.join(db, anna, "administrators");
                    await db.execute("INSERT INTO categories (id, name, sort_order) VALUES (1, 'General', 1)");
                    await db.execute("INSERT INTO boards (id, category_id, name, description, sort_order, topic_count, post_count, last_post_id) VALUES (1, 1, 'Welcome', 'v10 board.', 1, 1, 1, 1)");
                    await permissions.giveDefaults(db, 1);
                    await db.execute("INSERT INTO topics (id, board_id, user_id, title, created_at, post_count, view_count, last_post_id, last_post_at, pinned, locked, deleted) VALUES (1, 1, @u, 'Existing v10 topic', @now, 1, 0, 1, @now, 0, 0, 0)", { u: anna, now: now });
                    await db.execute("INSERT INTO posts (id, topic_id, user_id, body, created_at, edited_at, edited_by, deleted) VALUES (1, 1, @u, 'From Anna in v10.', @now, NULL, NULL, 0)", { u: anna, now: now });
                    await search.indexAll(db);
                }
                """);
            Assert.Equal((WebLingoCommandLine.Success, "", ""), Run("run", seed));

            var setup = Path.Combine(forum, "setup", "setup.wlg");
            var uploads = "uploads=" + uploadsDir;
            Assert.Equal((WebLingoCommandLine.Success, "Upgraded the forum's database 'forum' on sqlite from version 10 to 11.\n", ""),
                Run("run", setup, uploads));
            Assert.Equal((WebLingoCommandLine.Success, "The forum's database 'forum' is at version 11 already: nothing to do.\n", ""),
                Run("run", setup, uploads));

            var server = WebLingoWaspServer.Create(Path.Combine(forum, "site"), 0, new Dictionary<string, string>(), out var error, out _);
            Assert.True(server is not null, error);
            await server.StartAsync();
            try
            {
                var address = server.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
                using var anna = new Browser(address);
                var (status, body, at) = await anna.Post("/account/sign-in", ("name", "Anna"), ("password", "correct-horse"));
                Assert.Equal((HttpStatusCode.OK, "/"), (status, at));
                (status, body, at) = await anna.Post("/post/reply?topic=1", ("body", "Saved after v10->v11 upgrade."), ("action", "draft"));
                Assert.True(status == HttpStatusCode.OK && at.StartsWith("/drafts/edit?id=", StringComparison.Ordinal), at + "\n" + body);
                Assert.Contains("Drafts (1)</a>", body);
            }
            finally
            {
                await server.StopAsync();
            }
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(copy, recursive: true);
        }
    }

    /// <summary>
    /// Drafts: saved topics and replies are visible only to their author in <c>/drafts</c>, never shown on boards or in
    /// search, can be edited repeatedly without marking the eventual post as edited, can be deleted, and when posted take
    /// the posting timestamp with no edit mark until edited after posting.
    /// </summary>
    private static async Task DraftsAsync(string address, Browser anna, Browser bob)
    {
        using var guest = new Browser(address);
        var (_, _, guestAt) = await guest.Visit("/drafts");
        Assert.EndsWith("/account/sign-in?back=/drafts", guestAt);
        Assert.DoesNotContain("href=\"/drafts\"", (await guest.Get("/")).Item2);

        // Anna starts with no drafts.
        var (status, body) = await anna.Get("/drafts");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("You have no drafts.", body);
        Assert.Contains("href=\"/drafts\">Drafts</a>", body);

        // Empty draft is refused cleanly.
        (status, body, _) = await anna.Post("/post/new?board=1", ("title", ""), ("body", ""), ("action", "draft"));
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("Write a title or some text before saving a draft.", body);

        // Anna saves a partial new-topic draft (title only, body empty), then edits it twice.
        (status, body, var at) = await anna.Post("/post/new?board=1", ("title", "Unfinished Draft Topic"), ("body", ""), ("action", "draft"));
        Assert.True(status == HttpStatusCode.OK && at.StartsWith("/drafts/edit?id=", StringComparison.Ordinal) && at.EndsWith("&saved=1", StringComparison.Ordinal), at + "\n" + body);
        Assert.Contains("Your draft is saved.", body);
        Assert.Contains("Drafts (1)</a>", body);
        var topicDraftId = Regex.Match(at, "id=(\\d+)").Groups[1].Value;

        (status, body, at) = await anna.Post($"/drafts/edit?id={topicDraftId}", ("title", "Draft Topic v2"), ("body", "First draft text."), ("action", "draft"));
        Assert.Equal((HttpStatusCode.OK, $"/drafts/edit?id={topicDraftId}&saved=1"), (status, at));
        Assert.Contains("Your draft is saved.", body);

        // Anna also saves a reply draft on topic 32.
        (status, body, at) = await anna.Post("/post/reply?topic=32", ("body", "Unposted reply draft zephyrword."), ("action", "draft"));
        Assert.True(status == HttpStatusCode.OK && at.StartsWith("/drafts/edit?id=", StringComparison.Ordinal), at + "\n" + body);
        var replyDraftId = Regex.Match(at, "id=(\\d+)").Groups[1].Value;

        // Anna sees both drafts in one place (/drafts) and header shows Drafts (2).
        (status, body) = await anna.Get("/drafts");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("Drafts (2)</a>", body);
        Assert.Contains("Draft Topic v2", body);
        Assert.Contains("Unposted reply draft zephyrword.", body);

        // Neither draft appears on the board, in topic 32, or in search.
        Assert.DoesNotContain("Draft Topic v2", (await bob.Get("/board?id=1")).Item2);
        Assert.DoesNotContain("zephyrword", (await bob.Get("/topic?id=32")).Item2);
        var searchDraft = (await bob.Get("/search?q=zephyrword")).Item2;
        Assert.Contains("No post has all of those words.", searchDraft);
        Assert.DoesNotContain("Unposted reply draft", searchDraft);

        // Strict privacy: Bob sees 0 drafts on /drafts and gets 404 on Anna's draft edit and delete URLs.
        (status, body) = await bob.Get("/drafts");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("You have no drafts.", body);
        Assert.DoesNotContain("Draft Topic v2", body);
        Assert.Equal(HttpStatusCode.NotFound, (await bob.Get($"/drafts/edit?id={topicDraftId}")).Item1);
        Assert.Equal(HttpStatusCode.NotFound, (await bob.Get($"/drafts/delete?id={topicDraftId}")).Item1);
        Assert.Equal(HttpStatusCode.NotFound, (await bob.Get($"/drafts/edit?id={replyDraftId}")).Item1);

        // Anna edits and posts the topic draft -> published with no "Edited" marker, and draft is removed.
        (status, body, at) = await anna.Post($"/drafts/edit?id={topicDraftId}",
            ("title", "Final Draft Topic"), ("body", "Published body from draft."), ("action", "post"));
        Assert.True(status == HttpStatusCode.OK && at.StartsWith("/topic?id=", StringComparison.Ordinal), at + "\n" + body);
        Assert.Contains("<h1>Final Draft Topic</h1>", body);
        Assert.Contains("<p>Published body from draft.</p>", body);
        Assert.DoesNotContain(" · Edited ", body);
        Assert.Contains("Drafts (1)</a>", body);
        Assert.Equal(HttpStatusCode.NotFound, (await anna.Get($"/drafts/edit?id={topicDraftId}")).Item1);

        // Editing the now-posted message DOES mark it as edited.
        var postedId = Regex.Match(body, "href=\"/post/edit\\?id=(\\d+)\"").Groups[1].Value;
        (status, body, _) = await anna.Post($"/post/edit?id={postedId}",
            ("title", "Final Draft Topic"), ("body", "Edited after posting."), ("action", "post"));
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("<p>Edited after posting.</p>", body);
        Assert.Contains(" · Edited ", body);

        // Anna deletes the remaining reply draft via /drafts/delete.
        (status, body) = await anna.Get($"/drafts/delete?id={replyDraftId}");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("Delete this draft?", body);
        Assert.Contains("Unposted reply draft zephyrword.", body);
        (status, body, at) = await anna.Post($"/drafts/delete?id={replyDraftId}");
        Assert.Equal((HttpStatusCode.OK, "/drafts"), (status, at));
        Assert.Contains("You have no drafts.", body);
        Assert.Contains("href=\"/drafts\">Drafts</a>", body);
        Assert.DoesNotContain("zephyrword", (await anna.Get("/topic?id=32")).Item2);
    }

    private static (int, string, string) Run(params string[] arguments)
    {
        var (output, error) = (new StringWriter(), new StringWriter());
        var exit = WebLingoCommandLine.Run(arguments, output, error);
        return (exit, output.ToString(), error.ToString());
    }
}
