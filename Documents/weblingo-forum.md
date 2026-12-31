# WebLingo Forum — Design

This is the design of WebLingo Forum, a discussion forum written in WASP. It is split into a shared base installation (`Examples.wasp/WebLingoForum.Base`) and two example forums hosted over that base (`Examples.wasp/WebLingoForum` and `Examples.wasp/WebLingoForum2`). It records what the owner asked for, how the forum is built, what it needs from WASP, and the parts it is built in. Each part is a task in `TO-DO.md`.

A choice the owner has not made is marked **Guess** and can still change. A guess never settles a decision the owner keeps (`AGENTS.md`, section 3).

------

# 1. What was asked

The owner's answers to "Extensive WASP Example", 23 November 2026:

- **What.** An original forum written in WASP, not a conversion of a PHP forum. It should be powerful and customizable, so that it can be branded and customized for different clients (A1 (c)). Its name is WebLingo Forum until the owner names it.
- **Where.** `Examples.wasp/WebLingoForum` (A2).
- **What it needs first.** Uploaded files (A3), sessions (A4) and mail (A5), each built into WASP first. All three were done and installed by 25 November 2026: "Uploaded Files in WASP" (`8da8353`), "Sessions in WASP" (`a69a546`) and "Mail: `std:mail`" (`2f44df3`).
- **Its databases.** Every database `std:db` reaches: SQLite, SQL Server, MySQL and PostgreSQL (A6 (b)).

The forum also served the pilot, "WASP Pilot: the Forum in Real Use": served under IIS on this machine, used by the owner alone (A1 (b) there), until the owner ended it on 28 November 2026, its log of warnings and errors never written. That is why it is built like a product, not like a demonstration.

------

# 2. What it does

A forum as people know it from phpBB, FluxBB and Discourse's plain pages:

- **Boards.** Boards are grouped in categories. Each board lists its topics: pinned ones first, then the most recently active, with page numbers. The front page lists the categories and their boards, each with its topic and post counts and its latest post.
- **Topics and posts.** A topic is a title and its posts, in order, with page numbers. A member starts a topic, replies, quotes another post, edits their own posts and deletes them, within the board's permissions. Posts are written in Markdown (section 3.7). A preview shows a post before it is sent. A member can also save a new topic or a reply as a **draft** (`drafts`, schema version 11), kept privately so only its author sees it in `/drafts` (`Drafts` / `Drafts (N)` in the navigation), never shown on boards, in topics, or in search, and never accessible to other members, moderators, or administrators. A draft can be edited and saved again, previewed, deleted (`/drafts/delete`), or posted (`/drafts/edit`): posting creates the topic or reply with the timestamp of posting (not the time the draft was created or edited) and with no edit mark (`edited_at` remains null until edited after posting), then deletes the draft. Until each board's permissions come, in part 4, any member signed in writes on any board, and a locked topic takes no replies and no changes. A post has at most 20,000 characters and a title 200. A topic's first post is edited with its title, and is deleted only where it is the topic's only post, the topic going with it. A deleted post is kept, marked deleted, for a moderator to restore (**Guess**, each).
- **Members.** Anyone can sign up with a name, an address and a password; the address is confirmed by mail. Members sign in and out and reset a forgotten password by mail. A profile holds a display name, an avatar, a signature, a time zone and a language. There is a list of members, and a page of each, which only members see, a guest sent to sign in first, the header offering the list to members alone (the owner's request, 30 November 2026, for the list; each member's page with it, **Guess**).
- **Reading.** The forum remembers what each member has read, so new posts are marked and a topic opens at the first unread post. A member can watch a topic and get mail when someone replies. A post written before a member joined is never new to them, a member watches the topics they start, and a watcher is mailed of a topic's next reply, then of none until they have read it again (**Guess**, each). A topic's views are counted once for each reader: the topics a reader's browser has had a view counted of are kept in a cookie of the forum's own, `viewed`, their ids, the last 300, under 4 KB, a session cookie whose path is the topic pages', `/topic`, with WASP's defaults, `HttpOnly` and `SameSite=Lax`, unsigned, so that a changed or cleared one only counts a view again, or not at all, and a topic's page still only reads its session; a known crawler's view is not counted, one whose `User-Agent` has `bot`, `crawler`, `spider`, `slurp`, `mediapartners` or `facebookexternalhit`; and a board may count none, its administration's choice, its topics' rows then showing no views (the owner's answers, 26 November 2026, "A Topic's View Without a Write Each", A1 (b) and A2 (b)). A view writes nothing of its own: it is counted in the memory the site's requests share, `std:shared`'s `Shared.add`, and a topic's views are written to its database all at once, one `UPDATE`, taken with `Shared.take` so that no two requests write them, once 20 have been counted, or at the view that comes a minute after the first of them; a board's rows and a topic show the views written and those not yet, and those not yet written are lost where the site's process stops (the owner's answer, A1's (c) of "A Topic's View Without a Write Each", built with "Memory a Site's Requests Share", 27 November 2026; the 20 views and the minute **Guess**, `viewsWritten` and `viewsWait` in `site/lib/topics.wlg`).
- **Groups and permissions.** Every member belongs to one or more groups: guests (anyone not signed in), members, moderators, administrators, and any others the administrator makes. Each board gives each group its permissions: to see the board, read it, start topics, reply, edit and delete one's own posts, and moderate. A member has every permission any of their groups gives. A reader not signed in has the guests' group's alone, and an administrator every permission on every board. A new board gives guests seeing and reading it, members writing on it too, and moderators moderating it (**Guess**, each). A board a reader may not see is not there for them; one they see but may not read shows them no topics.
- **Moderation.** Moderators lock, pin and move topics, take them off-line, hidden from all but their board's moderators and the administrators, and bring them back on-line (the owner's answer, 30 November 2026, in place of deleting and restoring them, which did the same), and pin and lock a topic as they start it, an announcement among them, by two boxes the new topic's form gives them alone (the owner's answer, 30 November 2026). A board's moderators, and the administrators, make it members only, or open it to guests again, by a switch on the board's page, which takes away the guests' groups' "see" and "read" on it, or gives them back, as the board's permissions would (the owner's request, 30 November 2026). An administrator alone takes a whole board off-line there, and brings it back: only the administrators and its moderators see it then, nor any of its topics, tagged "Off-line" for them, the board kept in the settings' `offlineBoards` (the owner's answer, 30 November 2026). They edit and delete any post on their boards. They ban a member, for a time or for good. Members report posts, and moderators work through the reports. The forum logs every moderator's action. A moderator of a board replies to its locked topics and changes their posts; moves a topic to a board they moderate too; deletes a topic's first post only with the topic; and restores a post they deleted from the log. A deleted topic is kept, and its board's moderators still see it. Whoever moderates any board reads every report and the whole log, on the boards they moderate the reports, and bans any member but an administrator, for a day, a week, 30 days or for good; a banned member cannot sign in, and is told until when and why (**Guess**, each).
- **Private messages.** Members write to one another in conversations of two or more people, with unread counts. A member begins one with at most ten others, named by their names; reads only the conversations they are in, which no moderator reads; and may leave one, the others keeping it. The header counts the messages new to a member, and no mail tells of them (**Guess**, each). Every link to them and every page of theirs says "private", the header's "Private" (the owner's mockup, 30 November 2026), their pages' "Private messages" and "New private message", and a member's "Send a private message", and the form's "To" says that only the members it names read one, so that none is taken for a topic, which starts from its board's "New topic" and is for everyone who reads the board (the owner's request, 30 November 2026).
- **Search.** Searches posts and topic titles by words, within a board or by an author.
- **Avatars and attachments.** Members upload an avatar, and attach files to posts, within limits the administrator sets. An avatar is a PNG, JPEG, GIF or WebP picture of at most 256 KB; a post has at most 5 files, each at most 2 MB, of pictures, PDF documents, ZIP archives and text in UTF-8; and the administrator changes each limit, 0 turning avatars or attachments off. A post's files are attached as it is posted, a preview keeping none, and an edit removes and adds them. A picture attached is shown in the post, any other file is a link to save it. A post's files are read by whoever may read its board, a deleted post's and a deleted topic's by its moderators alone. The forum's logo, a picture of at most an avatar's size, is shown before its name (**Guess**, each).
- **Administration.** Pages for the forum's settings: its name and description, its logo and colours, which features are on, its language and time zone, and whether sign-up is open. Further pages manage categories and boards, groups and their permissions, and members. Administrators alone see them. A category is removed only without boards, and a board only where it has never had a topic; the forum's own four groups stay, and a group an administrator makes may do nothing until a board says so; an administrator confirms a member's address, and never takes themselves out of the administrators' group (**Guess**, each). The logo, uploaded on the settings page, is kept and sent as members' files are (part 8). An administrator mails anyone from the forum's address, `/admin/mail`, members by their names, or any address (the owner's request, 1 December 2026): each recipient is mailed on their own, so that none sees another's address, at most 20 at once; the mail is plain text, sent as written, its replies coming to the administrator's own address where they choose; a recipient whose mail could not be sent is left in its "To" to be tried again; and each recipient mailed is logged in the moderation log, a member by their name, with the mail's subject, never an address (**Guess**, each). A member's page in the administration links to it, its "To" their name. Every mail the forum sends, its own and an administrator's, sent or not, is recorded, and the administration's "Mail sent", `/admin/sent`, lists them, the latest first, 50 to a page (the owner's request, 1 December 2026; section 3.10).
- **Customization** (section 3.5). A client's forum gets its own look, texts and code, kept apart from the forum's, so that a new version of the forum does not overwrite them.

No page needs JavaScript to be read or used (**Guess**). A page may still use a script to make itself nicer, such as a preview that does not reload the page.

------

# 3. How it is built

## 3.1 Its folders

The forum is split into a shared base installation (`Examples.wasp/WebLingoForum.Base`) and separate forum sites hosted over it (`Examples.wasp/WebLingoForum` and `Examples.wasp/WebLingoForum2`). Everything a site must not serve lives beside its `site/` folder:

```text
Examples.wasp/
  WebLingoForum.Base/     shared base installation (not served directly)
    README.md             overview and how to build a forum over this base
    setup/                installer.wlg, setup.wlg, copy-editor.wlg
    site/                 shared pages, lib/, layouts/, includes/, css/
      index.wasp          /               categories and boards
      board.wasp          /board?id=3     a board's topics
      topic.wasp          /topic?id=42    a topic's posts
      post/, drafts/, account/, members/, messages/, search.wasp, mod/, admin/
      layouts/, includes/, components/, css/, js/, lib/, texts/, plugins/
    tests/                shared module tests (run with weblingo test)
  WebLingoForum/          Forum 1 (classic look over WebLingoForum.Base)
    data/, setup/, site/ (wasp.config with "base", web.config)
  WebLingoForum2/         Forum 2 (dark editorial look over same base)
    data/, setup/, site/ (wasp.config, web.config, custom look & plugin)
```

The uploaded files are outside the site. Writing a file into the site's folder would reload the site and would put the file where WASP serves it. The site's `wasp.config` lets the site write only `../data/uploads`, through `"files"`.

Pages are found by their path, as WASP finds every page. A topic is therefore `/topic?id=42`, not `/topic/42` (**Guess**): WASP has no route parameters, and they are not needed to build the forum.

## 3.2 Its modules

The pages and handlers hold no SQL. They call the forum's modules in `site/lib`, one for each area: `boards.wlg`, `topics.wlg`, `posts.wlg`, `drafts.wlg` (members' private saved drafts), `reading.wlg` (what each member has read, and the topics they watch), `users.wlg`, `tokens.wlg` (the links mailed to members), `groups.wlg`, `permissions.wlg`, `moderation.wlg` (what moderators do, bans, reports and the log), `messages.wlg` (private messages), `search.wlg`, `settings.wlg`, `mail.wlg`, `markdown.wlg`, `texts.wlg`, `hooks.wlg`, `sql.wlg` and `schema.wlg`; and, for the pages, `forum.wlg`, `pages.wlg` (the pages that read), `accounts.wlg` (the account's pages), `writing.wlg` (the pages that write, including drafts), `moderating.wlg` (the moderators' pages, and a post's report), `administering.wlg` (the administration's pages, whose changes `administration.wlg` makes) and `messaging.wlg` (the private messages' pages).

The database is the one the configuration names `"forum"`, as `Database.open("forum")` opens it, closed at the end of its `using`; the provider pools its connections. `forum.wlg` gives a request its forum, its settings and texts read once, and `pages.wlg` what each page shows, read once for each request, so that a page and its layout, which both ask for it, share it: a module runs once for each request (the WASP User Manual, section 8). The modules give data, which the pages and their components write.

## 3.3 One schema, four databases

Each database speaks its own SQL, and `std:db` passes SQL on as it is. So the forum's SQL keeps to what all four share, and `lib/sql.wlg` gives what differs, chosen by `db.provider`:

- **Making tables.** The schema is described once, in `lib/schema.wlg`, as tables, columns, keys, foreign keys and indexes, its columns of a few kinds: an identity, a member's id (22-character zero-padded Base-62 GUID), an integer, a Boolean, a short text, a long text and a date. `setup.wlg` writes each database's own DDL from it: an identity is `INTEGER PRIMARY KEY` in SQLite, `BIGINT IDENTITY` in SQL Server, `BIGINT AUTO_INCREMENT` in MySQL and `BIGINT GENERATED BY DEFAULT AS IDENTITY` in PostgreSQL; a member's id (`userId`) is `TEXT` in SQLite, `NVARCHAR(22) COLLATE Latin1_General_BIN2` in SQL Server, `VARCHAR(22) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin` in MySQL and `VARCHAR(22)` in PostgreSQL so that Base-62 ids compare with exact case on every provider. A long text is `NVARCHAR(MAX)` in SQL Server, `MEDIUMTEXT` in MySQL and `TEXT` in the others; a date is `DATETIME` in SQLite, `DATETIMEOFFSET(3)` in SQL Server, `DATETIME(3)` in MySQL and `TIMESTAMPTZ(3)` in PostgreSQL. No name is a word one of them keeps for itself: the groups' table is `member_groups`, MySQL keeping `GROUPS`.
- **Member ids (schema version 10).** Each member's `users.id` is a cryptographically random 128-bit UUIDv4 (`std:crypto` `randomBytes(16)` with RFC 4122 version 4 and variant bits set) encoded in fixed-width zero-padded Base 62 (`0-9A-Za-z`, always 22 characters, range `0000000000000000000001` through `7n42DGM5Tflk9n8mt7Fhc7`). Query parameters and session values are validated by `userIdOf()` (`lib/forum.wlg`) and `users.isId()` (`lib/users.wlg`); legacy integer ids and malformed values are rejected with 404 (or treated as signed out in sessions). Upgrading a v9 (or earlier) database with `setup/setup.wlg` migrates `users.id` and all 20 referencing user-id columns across 15 child tables in-place (`schema.upgradeToV10`), preserving all existing users, groups, topics, posts, uploads, avatars, bans, reports, private messages and mail records; any existing sessions holding integer user ids are safely treated as signed out once.
- **A new row's id.** SQLite and PostgreSQL use `RETURNING id`, SQL Server `OUTPUT INSERTED.id`, and MySQL `SELECT LAST_INSERT_ID()` on the same connection.
- **A page of rows.** SQLite, MySQL and PostgreSQL use `LIMIT @count OFFSET @skip`; SQL Server uses `OFFSET @skip ROWS FETCH NEXT @count ROWS ONLY`.
- **Names.** Every table and column name is lower case, in snake case (`post_count`). PostgreSQL folds names that are not quoted to lower case, and MySQL on Linux compares table names by case, so these names read the same back from all four.
- **Dates.** Every date is a UTC instant the forum writes itself, never the database's own `NOW()`. It goes in as a value and comes back as a date (the Standard Library Reference, section 17). A page shows it in the reader's time zone.
- **Its version.** A table `schema_version` holds the schema's version. A later version of the forum upgrades the database with `setup.wlg`, step by step, in a transaction where the database allows DDL in one.

`setup.wlg`, run with `weblingo` as an administrator runs `wasp sessions create`, makes the tables in the database its `weblingo.config` names. It also makes the first administrator and the forum's first category and board, and for SQLite it makes `data/` (**Guess**: a script, as example2 and example3 have, rather than an install page on the site, which anyone who found it first could use).

## 3.4 Signing in, and keeping members safe

- **Whose an address is.** No page tells anyone whether an address is a member's (the owner's request, 30 November
  2026). Signing up with a member's address answers as for a new one, "We sent a link to…", and mails the member that
  someone has just signed up with it, with links to sign in and to choose a new password, making no account; the page
  for a forgotten password answers the same whether the address is a member's or not. A name taken is said, since
  members' names are public. Where the forum's settings confirm no address, a new member is signed in at once, which a
  member's address cannot be, so that the sign-up page says it is taken there.
- **Sessions.** A signed-in member is their 22-character Base-62 GUID id in the request's session, `request.session["user"]` (legacy integer session values from pre-v10 databases are ignored and treated as signed out). Signing in renews the session (`s.renew()`) and signing out ends it; so does changing one's password renew it. Under IIS, sessions are kept in the forum's database, so that every process serving the forum shares them. A page that only reads its session says so, `session readonly;`, so that a browser's requests do not wait for one another.
- **Passwords** are hashed with `crypto.hashPasswordAsync`. Failed sign-ins are counted for each account: five in 15 minutes make the next wait, even with the right password, and a reset password forgets them. They are counted for each address they come from too, to any name, a member's or not, so that one client trying many accounts waits as well: 20 in 15 minutes make that client's next sign-in wait, whatever its name and password (**Guess**: the count, higher than an account's, since many members may share one address, behind a company's or a school's router). The address is `request.clientAddress`, a trusted proxy's word for it behind one (the specification's section 9, "M0.23 parts", part 4; the WASP User Manual, `"proxies"`), none where the host gives none, and nothing counted then. As built: the table `sign_in_address_failures`, the schema's version 8, its rows older than 15 minutes removed as a failure is written, so that it keeps only what counts, and a sign-in that succeeds forgetting none (**Guess**), so that a client trying many accounts cannot clear its count with one of its own. A sign-in that names no member checks its password against a hash all the same, so that it takes as long as one that does.
- **Links mailed.** A link to confirm an address, good for 48 hours, or to reset a password, good for an hour, holds 256 random bits, kept only as their SHA-256, used once. The link's address is the settings' `"address"`, where given, so that a request's `Host` header cannot send a member's link elsewhere. Asking for a reset says the same whether the address is a member's or not; signing up says that a name or an address is someone's already, as forums do.
- **Forms.** WASP refuses a form another site sends (the WASP User Manual, section 9, "Requests from other sites"). The forum adds `request.csrfToken` to its forms and checks it too.
- **What members write.** Post text is escaped wherever it goes. Markdown makes only the HTML its renderer writes (section 3.7). Links get `rel="nofollow ugc noopener"`.
- **Uploads.** An avatar or attachment is checked by its size and by its first bytes, not by its name. It is kept under a random name in `data/uploads`. It is sent back with its type, and with `Content-Disposition: attachment` unless it is an image. As built (part 8): `site/lib/uploads.wlg` knows a file by the bytes it begins with, PNG's, JPEG's, GIF's, WebP's, PDF's and ZIP's, and takes text that is UTF-8 throughout, without a NUL; keeps it as 32 hexadecimal digits of the platform's random bytes, without an extension, its row in `uploads` (the schema's version 7) holding its type, the name it came with, its last part without control characters, its size, its member and its post; and sends it by `response.sendFile`, with `Cache-Control: no-cache`, `private` for an attachment, its tag answering a browser that has it, `/avatar?id=<base62>`, `/attachment?id=12` and `/logo`, each a handler, an attachment a reader may not read a 404, as one that is not there. A member's new avatar, and a new logo, replace the old, its file with it, and so does an edit's removing a file.

## 3.5 Customization

Every piece of the forum's look is a file of its own: the layout, each include (its header, its footer, the trail of links above a page), each component (a post, a topic's row, a board's row, a member's card, the page numbers), and the CSS. The CSS takes its colours from custom properties, which the layout sets in its `<style>` from the forum's settings, each a colour `#rrggbb`, or the default. An administrator therefore changes the name, logo and colours without touching a file. The trail above a page reads as breadcrumbs: Home, with a house, then each page above it, then the page itself, in bold and not a link, a chevron between each, Home alone on the front page (the owner's request, 30 November 2026). Its type is a size larger than the browser's, 17 pixels, and 18 on a phone, and its pages are kept tight, a wider column, less padding and less space between boxes, so that more of a page is its content (the owner's request, 30 November 2026).

A client's own files change more: they replace a layout, an include, a component, a stylesheet, a text or a module of the forum's. They stay in a folder of the client's, apart from the forum's, so that a new version of the forum leaves them alone. A client's folder is a site of its own, which lies over the forum's site, its base, as its `wasp.config` names it, `"base": "C:/WebLingoForum/site"` (the owner's answers, "Overlays in WASP"; the WASP User Manual, section 14, "A site over a base"): WASP takes a file from the client's folder where it has one, and from the forum's otherwise, and the forum's settings where the client's gives none; the client gives its own database and folder of files.

As built (part 9, split into `WebLingoForum.Base`, `WebLingoForum`, and `WebLingoForum2` on 2026-12-29): the forum's look is its layout, includes, components, stylesheets and texts, and its logic its modules in `site/lib`, which the look's files call, never the other way, and no look's file reaches the database or renders Markdown: a text's HTML and the header's links come from the request's forum, `site.html(markdown, kind)` and `site.links()` (`lib/forum.wlg`), each through the plugins' filters (section 3.8). The shared base (`WebLingoForum.Base/site`) has three files for a forum site to replace without copying the base's, each empty there: `css/custom.css`, linked after the forum's stylesheet and its colours, so that a site's rule has the last word; `texts/custom.wlg`, a site's texts in place of the base's of the same names (section 3.6); and `plugins/index.wlg`, the plugins the forum calls (section 3.8). Any other file of the look a forum site replaces whole, at its path (**Guess**, each). `Examples.wasp/WebLingoForum` hosts the classic forum over `WebLingoForum.Base/site` with minimal configuration, and `Examples.wasp/WebLingoForum2` ("Web Lingo Forum 2") hosts a visually distinct dark editorial forum (sidebar layout, board card grid, discussion feed, horizontal post cards, custom texts, `forum2` plugin, and `/guidelines` page) over the exact same `WebLingoForum.Base/site`, each with its own database and uploads folder.

## 3.6 Its texts

Every word the forum shows is a text in a module of its language, `texts/en.wlg`, exporting a map from a text's name to its words. A page reads `texts.get("board.newTopic")`, and texts with values use interpolation's holes, `texts.format("topic.replies", { count: 3 })`. The forum's language and each member's own pick the module, which `Module.import` loads once per request. A client's texts replace some of the forum's. The forum is written in English first, with one module, `en` (**Guess**).

## 3.7 Markdown

Posts, signatures and private messages are written in Markdown, rendered by the forum's own module, `lib/markdown.wlg`, written in WebLingo (**Guess**: a subset of CommonMark):

- paragraphs and line breaks, emphasis and strong emphasis, code spans and fenced code blocks;
- block quotes (a quoted post is one), lists, headings, horizontal rules;
- links and autolinks to `http`, `https` and `mailto` addresses only;
- images only where the forum's settings allow them, its `"images"`, false by default, a link to the image otherwise (**Guess**);
- the extensions MarkdownEditor.Web writes, MaxPad's: pipe tables, task lists, `==underline==`, `~~strikethrough~~`, `~subscript~`, `^superscript^`, and front matter, shown as it is written (the owner's answer, A3 (b) of "WebLingo Forum: MarkdownEditor.Web in the Post Form", read as the renderer following what MarkdownEditor.Web writes, as it changes).

The text of a post, a reply, a message and a signature is written in MarkdownEditor.Web, the owner's WYSIWYG Markdown editor (the owner's note on "Extensive WASP Example", and A1, A2 and A4 of its task): each a `<textarea data-markdown>`, which `site/js/forum-editor.js` replaces with the editor's `<markdown-editor>` where scripts run and the editor's files are in `site/js/markdown-editor`, so that the form works without them as it did. `setup/copy-editor.wlg` copies them there from a checkout of MarkdownEditor.Web beside this repository's, with its licence, MIT's, its copy committed (27 November 2026, from MarkdownEditor.Web's `be093fb`, the owner's A5 (a) of its task), and named in the repository's `THIRD_PARTY_NOTICES.md`; run again when the editor changes.

A quoted post begins its reply as a block quote, after a line naming who wrote it, the name escaped so that it is only text.

HTML in a post is text, escaped, never markup. The renderer writes only the elements above, each escaped as it is written. A page writes its output raw, `<%- %>`, which is the only raw output the forum has. Its tests feed it every kind of malformed input and check that nothing it writes escapes its elements.

## 3.8 Extending it

A client's code extends the forum through **hooks**, named points where the forum calls the modules listed in its `plugins/index.wlg`, which a client's folder replaces (**Guess**):

- **Events**, such as a post made, a member signed up, or a topic moved, called after the fact: `await hooks.run("post.created", { post: post, user: user })`.
- **Filters**, which can change a value on its way, such as a post's HTML or a page's navigation: `html = await hooks.filter("post.html", html, { post: post })`.

A plugin is a module in `site/plugins`, imported by its name, exporting a function for each hook it serves. The base keeps no code of its own in a plugin, so a plugin is the site's alone. As built (part 9): `lib/hooks.wlg` loads the plugins `plugins/index.wlg` lists, `export const plugins = ["forum2"];`, once for each request, each name letters, digits and hyphens, each plugin exporting a map, `hooks`, of the hooks it serves to its functions, an event's called with values in the plugins' order, each awaited, what it gives unused, and a filter's with a value and values, giving the next the value it gives. The events are `"post.created"`, `{ post, topic, user }`, after a topic's first post and a reply, and `"member.signedUp"`, `{ user }`; the filters `"html"`, a text's HTML with `{ kind, markdown }`, its kind `"post"`, `"signature"`, `"message"` or `"report"`, and `"nav.links"`, the header's links after the forum's own, `[text, path]` each. A plugin's error is its page's (**Guess**, each). `Examples.wasp/WebLingoForum2/site/plugins/forum2.wlg` expands `:rocket:` and `:spark:` in rendered Markdown, adds a link to `/guidelines` in the navigation, and writes each new post to the site's log.

## 3.9 Search

The forum keeps its own index (**Guess**): a table of each word's posts, `post_words`, filled when a post is written or edited, a topic's title kept with its first post's words. A word is letters and digits of any script, 2 to 40 of them, in lower case; a search takes up to 8 words, whole, and gives the posts that have all of them, the latest first, on the boards the reader may read, a deleted post or topic never; its results show where each post is and the beginning of its text, as it was written (**Guess**, each). A database whose posts came before the index has them indexed by `setup.wlg`'s upgrade. It works the same on all four databases, where each database's own full-text search does not (SQLite's FTS5, SQL Server's full-text catalogues, MySQL's `FULLTEXT` and PostgreSQL's `tsvector` differ in what they need and give).

## 3.10 Mail

The forum sends mail through `std:mail`: confirming an address, resetting a password, telling watchers of a reply, and the mail an administrator writes, sent as written (section 2, "Administration"). Its server is `wasp.config`'s `"mail"`, its password kept as `{ "env": … }` or `{ "file": … }`. Each mail's subject and text are texts of the forum's (section 3.6). Mail is sent while the request runs, since WASP has no background work. A reply's notifications are sent after the reply is saved, so a failed mail never loses a post; a watcher whose mail failed is mailed of the next reply instead. Each says who replied to which topic, with a link to its first post new to the reader.

Each mail, sent or not, is recorded in the table `mail_sent`, the schema's version 9: the address it went to, its member, where it went to one, what it was (`confirm`, `signedUpAgain`, `reply`, `reset`, or `written` by an administrator), its subject, cut to 300 characters, the administrator who wrote it, whether it went, and why not, cut to 500 (**Guess**, each). Its text is never kept, since a confirmation's or a reset's link holds a token, and an administrator's mail is their own words to one person (**Guess**). A mail that cannot be recorded, in a database `setup.wlg` has not upgraded yet among the reasons, is a warning in the site's log, and is sent all the same. The administration's "Mail sent", `/admin/sent`, lists the records, each with its member's name and its writer's.

------

# 4. What it needs of WASP

Two things the forum needed are built:

- **A response's bytes.** Built (25 November 2026, "Sending Files Back in WASP"): `response.write(bytes)` writes bytes as they are, and `await response.sendFile(path, type, { download })` sends a file the forum keeps outside its site, `data/uploads`, its folder in `wasp.config`'s `"files"`, with its tag, ranges and name (the WASP User Manual, section 9, "Sending a file").
- **A client's files in place of the forum's.** Built (25 November 2026, "Overlays in WASP"): a client's folder is the site's root, its `wasp.config` naming the forum's site as its base, `"base": "C:/WebLingoForum/site"`, its files taken first, the forum's after, and the forum's settings where the client's gives none (the WASP User Manual, section 14, "A site over a base").

The first gives part 8 its avatars and attachments, the second part 9 its clients.

------

# 5. How it is tested

- **Its modules** are tested with `weblingo test`, in `tests/`: the Markdown renderer, the texts, the permissions, the schema's DDL for each database, and the modules on a SQLite database made for each run.
- **The whole forum** is tested by `ForumTests` in `WebLingo.Templates.Tests`, as `WaspServeTests` tests the examples. It serves the site with `wasp serve` and walks through it as a member does: signing up (its mail caught by the tests' SMTP server), signing in, posting, replying and moderating. It runs on SQLite always. It runs on SQL Server where one answers on this machine, and on MySQL and PostgreSQL where their downloads are in `Databases` (`DatabaseServer`), as the other database tests do.
- **Under IIS and FastCGI**, the forum is tried by hand once it is deployed: by `Scripts/add-wasp-site.wlg` under IIS, and behind nginx through `wasp fastcgi`.

------

# 6. The parts

Each part is a task in `TO-DO.md`, landed on its own and tested on all four databases where they are on this machine:

1. **Foundations.** The folders. `lib/sql.wlg` and `lib/schema.wlg`, and `setup.wlg` making the database on each of the four databases with its first administrator, category and board. The settings and the texts. The layout, its includes and the CSS with its colours from the settings. The front page, a board and a topic, read from the database. The tests' frame: `weblingo test` and `ForumTests`.
2. **Members.** Signing up with an address confirmed by mail, signing in and out with sessions, a forgotten password reset by mail, and limits on failed sign-ins. The profile (without its avatar) and the list of members.
3. **Writing.** Starting topics, replying, quoting, editing and deleting one's own posts. The Markdown renderer and previews. Page numbers. Unread posts. Watching a topic, with its mail.
4. **Permissions and moderation.** Groups and each board's permissions for each group. Moderators' locking, pinning, moving, deleting and restoring. Editing others' posts. Bans. Reports and the moderation log.
5. **Administration.** The settings pages, categories and boards, groups and their permissions, and members.
6. **Private messages.**
7. **Search.**
8. **Avatars and attachments**, sent back by `response.sendFile`.
9. **Customization.** A client's files in place of the forum's, a folder over the forum's site. Hooks and an example plugin. An example client, with its own look, texts and plugin. Hooks and an example plugin. An example client, with its own look, texts and plugin.
10. **Deployment.** The forum's `README.md`. Its deployment under IIS by the repository's `Scripts`, and behind nginx and Apache through FastCGI. The WASP User Manual pointing to it. A measurement of its pages under load, with `WebLingo.Benchmarks --load --url`. As built: the README's "Deploying it", under IIS by `Scripts/add-wasp-site.wlg`, behind nginx and Apache through `wasp fastcgi`, nginx's `client_max_body_size` raised for a post's files, and a client's forum over the installed one; `WebServerTests.NginxServesTheForumFromWaspFastCgi`; and `WebLingo.Benchmarks --load --site forum`, the forum's pages as a guest reads them. Measured (25 November 2026), `wasp serve` on a Windows development machine of 8 logical processors, the forum on SQLite as `setup.wlg` makes it, the clients on the same machine, 5 s each after 2 s, requests a second and their median and 99th percentile:

    | Page | 1 client | 4 clients | 16 clients | 64 clients |
    |---|---:|---:|---:|---:|
    | front page, `/` | 62, 17 ms, 38 ms | 183, 20 ms, 47 ms | 180, 87 ms, 172 ms | 166, 381 ms, 543 ms |
    | a board, `/board?id=1` | 88, 10 ms, 31 ms | 145, 25 ms, 60 ms | 135, 108 ms, 306 ms | 152, 420 ms, 668 ms |
    | a topic, `/topic?id=1` | 52, 18 ms, 38 ms | 40, 20 ms, 1,524 ms | 42, 42 ms, 3,351 ms | 39, 728 ms, 9,537 ms |
    | a search, `/search?q=forum` | 67, 12 ms, 58 ms | 136, 27 ms, 102 ms | 119, 126 ms, 280 ms | 142, 454 ms, 726 ms |

    Every answer was right. The pages that only read level off at 4 clients, at about 140 to 185 a second, as though something served them one at a time; a topic's page, which counts each view, a write to SQLite's one file, at about 40, its slowest waiting seconds for SQLite's lock.

    **Under load, found** (25 November 2026, the task "WebLingo Forum: Pages Under Load"). Each page under one client, probed piece by piece, a page of `ok` taking 0.63 ms: opening the database and closing it about 0.1 ms; the modules a request imports, `lib/forum.wlg` and those it imports, run anew for each request, as a module runs once for each execution, about 2.7 ms; and the texts, imported while the request ran, `Module.import`, about 2 ms more than imported with their importer, 2.77 ms against 0.85, a module imported while a request runs joined to its program anew each request. With 4 clients and more, `wasp`'s requests share .NET's workstation collector, a console program's own, `wasp` using about 2.3 of the 8 processors: with the server collector, `DOTNET_gcServer=1`, the front page took 385 a second at 4 clients in place of 183, and a board 410 at 16 in place of 135, the same forum. And a topic's view waits for SQLite's lock, its journal rolled back, which every reader takes too. Changed, the forum's own: `setup.wlg` puts a SQLite database's journal ahead of it, WAL, so that pages that read go on while one writes; and `lib/texts.wlg` imports English's texts, and a client's own, with itself. Measured again, as before, with the workstation collector, requests a second and their median and 99th percentile:

    | Page | 1 client | 4 clients | 16 clients | 64 clients |
    |---|---:|---:|---:|---:|
    | front page, `/` | 96, 8 ms, 25 ms | 264, 13 ms, 40 ms | 284, 53 ms, 131 ms | 237, 265 ms, 434 ms |
    | a board, `/board?id=1` | 121, 7 ms, 32 ms | 235, 15 ms, 47 ms | 226, 67 ms, 143 ms | 215, 291 ms, 452 ms |
    | a topic, `/topic?id=1` | 90, 10 ms, 29 ms | 122, 12 ms, 334 ms | 148, 21 ms, 1,434 ms | 180, 17 ms, 7,150 ms |
    | a search, `/search?q=forum` | 108, 7 ms, 33 ms | 200, 17 ms, 61 ms | 225, 66 ms, 156 ms | 211, 295 ms, 508 ms |

    What is left is WASP's, or a choice of the owner's, each a task of its own: the collector `wasp` runs with, "The Server Collector for `wasp`"; a topic's view, one write of SQLite's for each, some still waiting seconds, "A Topic's View Without a Write Each"; and a module imported while a request runs, "Dynamic Imports Joined Once", which found it compiled anew each request, where WASP keeps a page's other files' compilations, and keeps it now (`CompiledPage.Modules`, a cache as a page's components have), the texts imported so costing 1.10 ms a page in place of 3.25, an import with the page 0.96.

    **Under IIS** (27 November 2026). Deployed on the same machine as the README's "Under IIS" says, at `https://forum.wasp.localhost/`, WebLingo installed from this repository by `build.bat` (`WASP 0.26.0 (2026.11.27.1455)`), its pages tried as a guest reads them in a browser, then measured, `--load --site forum --url https://forum.wasp.localhost/`, 10 s each after 3 s, requests a second and their median and 99th percentile:

    | Page | 1 client | 4 clients | 16 clients | 64 clients | 256 clients |
    |---|---:|---:|---:|---:|---:|
    | front page, `/` | 181, 5.1 ms, 10.6 ms | 573, 6.4 ms, 16.2 ms | 603, 25.0 ms, 65.4 ms | 662, 94 ms, 156 ms | 675, 369 ms, 508 ms |
    | a board, `/board?id=1` | 143, 6.8 ms, 10.6 ms | 548, 6.6 ms, 18.6 ms | 601, 26.5 ms, 42.6 ms | 563, 108 ms, 306 ms | 587, 433 ms, 493 ms |
    | a topic, `/topic?id=1` | 132, 7.2 ms, 11.4 ms | 493, 7.6 ms, 14.4 ms | 516, 30.8 ms, 46.9 ms | 440, 127 ms, 608 ms | 486, 521 ms, 611 ms |
    | a search, `/search?q=forum` | 139, 7.0 ms, 10.4 ms | 439, 8.5 ms, 17.0 ms | 572, 27.6 ms, 45.6 ms | 577, 109 ms, 146 ms | 584, 437 ms, 481 ms |

    Every answer was right. At 16 clients the pages that only read served two to three times what `wasp serve` served them on 25 November, above, and a topic's page, which writes its view, 516 a second, its 99th percentile 47 ms in place of 1,434, none waiting seconds at 256 clients. Not one build measured both ways: what IIS changes of its own is not told apart from what WebLingo has gained since, its server collector among it.

The pilot, "WASP Pilot: the Forum in Real Use", then served it, from 27 November 2026, its site's `wasp.config` logging each warning and error to `C:\WWW\forum\data\logs`, outside the site, which the owner's use left unwritten; the owner ended it on 28 November 2026, a day in, so that the beta's testers try WebLingo in real use instead (`Documents/beta-release.md`).
