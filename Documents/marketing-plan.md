# WebLingo and WASP — Marketing Plan

**Written:** 30 November 2026, at the owner's request ("Design a step-by-step plan to announce and promote the
products"), when the first beta, 0.26, is drafted and waiting to be published (`Documents/beta-release.md`).
**Scope:** whom WebLingo and WASP are for, what to tell them, and the steps to announce and promote them, from the
private beta to a public launch and after. A plan, not a record: each step's owner and date are the owner's to set,
and the steps that need a decision of the owner's are listed at the end (section 9).

## 1. What there is to announce

- **WebLingo**, a scripting language that looks like JavaScript and is meant to have no surprises: conversions are
  explicit, conditions take Booleans, integer overflow is an error, `var` and `const` are block-scoped, there are
  classes without prototypes, `async` and `await`, modules, `using` for resources, and a standard library with
  databases (SQLite, SQL Server, MySQL, PostgreSQL), HTTP, mail, cryptography, files, workers and tests.
- **WASP**, Web Application Server Pages: HTML with WebLingo in it, as classic ASP and PHP pages are, its output
  escaped for where it stands in the page, as Go's `html/template` escapes it, with includes, layouts and components;
  deployed as PHP is, the runtime installed once on a server and each site only its files, reloaded as they change.
  It runs under IIS, behind nginx or Apache by FastCGI, or on its own HTTP server, with protection against cross-site
  request forgery, security headers, sessions, uploads and per-site permissions by default.
- **Tools**: VS Code's and Visual Studio's extensions, with a debugger that attaches to a running site, and Notepad++'s
  colouring; `weblingo test` and `std:test`.
- **A showcase**: WebLingo Forum, a complete forum written in WASP (`Examples.wasp/WebLingoForum`), which runs on all
  four databases.
- **Free and open source**, under the MIT License, on GitHub, for Windows (x64, x86, arm64) and Linux (x64, arm64).

What not to claim, since it is not so: that WebLingo runs JavaScript (it does not promise ECMAScript compatibility);
that it is fast (it is faster than CPython at loops, slower at most else, and far slower than Node.js, the
specification's section 5.6); that it is ready for sites others depend on (it is a beta, nothing frozen); that it needs
no .NET (it runs on .NET 10 for now, carried by the self-contained packages); or that it runs on macOS.

## 2. Whom it is for

In order of how strongly the product answers their need, which is the order to spend effort in.

1. **Owners of classic ASP sites on IIS.** Their sites are pages beside a `web.config`, written in VBScript or JScript,
   calling COM objects; Microsoft has announced that VBScript is being deprecated in Windows, and their usual way out
   is a rewrite in ASP.NET. WASP keeps their way of working: pages in a folder, `<% %>` blocks, COM objects through
   `windows:com` (`Server.CreateObject`'s equivalent), IIS, and no build step. The message: a modern language for the
   way you already deploy.
2. **PHP developers who want a stricter language**, with JavaScript's syntax, its errors caught where they happen
   rather than coerced away, and secure output by default.
3. **JavaScript developers who want PHP's deployment**: no bundler, no `node_modules`, no process to keep running per
   site; copy the files and they are served.
4. **Windows and .NET shops** that host on IIS and want a scripting language for small sites and administrative
   scripts (`Scripts/` installs WASP's sites with WebLingo itself).
5. **People interested in language design**, who read and discuss new languages: the decisions recorded in the
   specification, its register of approved and proposed choices, and the comparison with other languages.

## 3. The message

- **One line:** "WebLingo: a JavaScript-like language with no surprises, and WASP, server pages deployed like PHP."
- **Three points:** familiar syntax with strict, predictable semantics; pages deployed by copying files, under IIS,
  nginx, Apache or its own server; secure by default, escaping, CSRF and permissions included.
- **For classic ASP owners:** "Your pages, your IIS, your COM objects, in a language that is not going away."
- **Tone:** plain and honest about the state of things. A beta, with its limits said first, earns more trust from
  developers than a launch that claims too much; every number given is one the repository can reproduce.

## 4. Before announcing anything (from now until the public launch)

Each step is done before the public launch in section 6; the first two before the private beta grows.

1. **Publish the beta.** The draft "WebLingo 0.26, a beta" published, as `Documents/beta-release.md` describes; each
   later beta with notes saying what changed.
2. **Make the first five minutes work.** A newcomer, on a clean Windows machine and a clean Ubuntu, follows the root
   `README.md` and the getting-started guide from a release's download to a page served, timing it; every stumble
   fixed. This was done for 0.26 (part 1 of the beta); do it again for the release that is launched.
3. **A website, `weblingo.dev`.** One page that says what WebLingo and WASP are, shows a dozen lines of each, links the
   downloads and the documents, and a page per audience (the classic ASP one first). The documents themselves rendered
   as a site, from `Documents/`, so that they are read outside GitHub.
4. **A live demo.** WebLingo Forum running on a public server, read-only for visitors or reset each night, so that
   anyone sees WASP serving a real application before installing anything; and it becomes the project's own forum for
   questions later (section 7).
5. **A logo and a social image.** `Graphics/` has the logo; add the repository's social preview image on GitHub, so
   that a shared link shows it.
6. **The repository's front page.** The README's first screen says what it is, shows code, and links the download;
   GitHub's topics set (`programming-language`, `web-framework`, `iis`, `classic-asp`, `php-alternative`, `fastcgi`).
7. **Three articles written before launch**, published over the first weeks after it:
   - "Introducing WebLingo and WASP": what, why, the design's choices, the state of the beta.
   - "Moving a classic ASP page to WASP": one real page, before and after, its COM object kept.
   - "A forum in WASP": how WebLingo Forum is built, its pages, its database code and its tests.
8. **A five-minute video**: from download to a page served under IIS, and the debugger stopping in a page.
9. **The name cleared** for a wider launch, by a lawyer, and whether to register the mark decided (the owner's answer,
   A2 (a) of "Beta Release, Part 5"; the specification, section 12.3): the beta went out on a search alone.
10. **Signing considered.** Windows warns of an unknown publisher and Smart App Control blocks unsigned programs, which
    costs many first impressions; a code-signing certificate before the public launch is worth weighing (section 9).

## 5. The private beta (now, about four to six weeks)

1. **Choose 10 to 20 testers**, by hand: a few who keep classic ASP sites, a few PHP developers, a few who run IIS for
   a living, and one or two who know languages well. Ask each personally, saying what it is and what is asked of them:
   an hour or two, a small site or script of their own, and an issue for whatever goes wrong.
2. **Give them a short brief**: the release page, which package to take, one task to try (a script, a page, a site
   under their host), and where to report.
3. **Answer every issue within a day**, and release a beta a week or two apart, each saying what it fixed, so that
   testers see their reports matter.
4. **Ask each tester three questions at the end**: what was hardest, what they would use it for, and whether they would
   tell a colleague about it; and ask the willing ones for a sentence that may be quoted at the launch.
5. **Decide the launch** when the last beta has had a week without a new bug from a tester's first hour.

## 6. The public launch (one day, prepared over the week before)

1. **Pick the day**: a Tuesday or a Wednesday, early in the morning in the United States' Eastern time, when most of
   the audiences in section 2 read; not a day a large release from elsewhere is expected.
2. **Release the beta that is launched**, with its notes, the website and the demo up, the first article published.
3. **Post, in this order, an hour or so apart**, each in the owner's own words, saying it is the author's own project:
   - **Hacker News**, as a "Show HN", linking the website or the repository, with a first comment saying why it was
     made, what is unusual about it, and what does not work yet.
   - **Reddit**: r/ProgrammingLanguages for the design; r/webdev and r/dotnet for WASP; r/sysadmin for the classic ASP
     story; each post written for that community, following its rules on
     self-promotion.
   - **Lobsters**, by a member's invitation, tagged as the author's own.
   - **dev.to and Hashnode**, the first article cross-posted with a link to its original.
   - **Mastodon, Bluesky, LinkedIn and X**, a short post with the one line, a picture of code and the links.
4. **Stay with the threads all day**: answer every question, thank every report, say plainly what is not done; open an
   issue for each good suggestion and link it in the thread.
5. **The day after**: collect what people asked, misunderstood or wanted, and fix the documents and the website first.

## 7. After the launch (the next three months)

1. **One piece of content a week**, alternating:
   - tutorials: a site on SQLite in ten minutes; FastCGI behind nginx on Linux; sessions, uploads and mail; tests with
     `std:test`; debugging a running site;
   - migration: one classic ASP feature at a time (`Request`, `Response`, `Session`, ADO's recordsets, COM objects);
   - the design: why conditions take Booleans, why overflow is an error, how WASP escapes by context, how a reload is
     atomic;
   - honest numbers: the comparison with JavaScript, Python and Lua, reproducible with `WebLingo.Benchmarks
     --compare`, and what is being done about speed.
2. **Newsletters and aggregators**: send the best articles to newsletters that cover new tools and languages
   (Console.dev, the Changelog's news, .NET-focused weeklies), one at a time, and only once an article is worth it.
3. **Talks**: a short talk proposal to a .NET community event, a local meetup, and, for the language's design, a
   developer conference's or FOSDEM's call for papers; the five-minute video as the start of a longer one.
4. **A community**: GitHub's Discussions turned on for questions and ideas, the issues for bugs; later, the demo
   forum as the project's own forum, which shows WASP in use every day.
5. **Contributions**: once the owner accepts pull requests (now they are not), `CONTRIBUTING.md` says how, and a few
   issues labelled "good first issue" are kept open for newcomers.
6. **A steady release rhythm**, every two to four weeks, each with notes, so that the project is seen to be alive.
7. **Directories and lists**: the project added to awesome-lists of languages and of web servers, to Wikipedia only
   once independent sources have written about it, and to package managers people install from (winget, a Debian or
   Ubuntu repository, Homebrew once macOS is supported).

## 8. Measuring it

What to look at each week, and what it says:

| Measure | Where | What it says |
|---|---|---|
| Downloads of each package | GitHub's API, each release asset's `download_count` | How many try it, and on what |
| Visitors and their sources | GitHub's traffic page (14 days), the website's own privacy-friendly analytics | Which channel brings people |
| Stars and watchers | The repository | Interest, loosely |
| Issues opened by others, and how fast they are answered | The issues | Real use, and the project's care |
| Testers' and users' sites | Asked for, never tracked | Whether it is used for real |
| Mentions | Searches of the channels in section 6 | What people say about it |

Goals for the first three months after launch, to be set by the owner (section 9); a reasonable start: a thousand
downloads, fifty issues from people other than the owner, ten sites in real use that their owners tell us about.

## 9. What the owner decides

1. **When**: the private beta's length, and the launch day.
2. **Who speaks**: the owner's own name and accounts, or the project's, on each channel; posts read better from a
   person than from a brand.
3. **The website**: `weblingo.dev` built, where it is hosted, and whether it shows the documents themselves.
4. **The demo**: which server runs WebLingo Forum publicly, and whether visitors may post.
5. **Spending**, if any: a lawyer's clearance of the name and the mark's registration; a Windows code-signing
   certificate, a few hundred US dollars a year; Apple's Developer Program, 99 US dollars a year, once macOS is
   supported; the demo's server; none of the channels in sections 6 and 7 costs anything.
6. **Pull requests**: when they are accepted, which the launch's audience will ask.
7. **The goals** in section 8.

## 10. The steps in order

1. Publish the beta (section 4, step 1), and choose and brief the testers (section 5).
2. While the testers try it: the website, the demo, the README's first screen, the social image, the topics, the three
   articles and the video (section 4, steps 3 to 8).
3. Clear the name and decide on signing (section 4, steps 9 and 10; section 9).
4. Release betas as testers report; decide the launch (section 5).
5. Launch day (section 6).
6. The three months after: content weekly, newsletters, talks, community, releases, directories (section 7).
7. Measure weekly (section 8), and change the plan by what it shows.
