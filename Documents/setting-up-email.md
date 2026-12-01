# Setting Up Email for a WASP Site

This guide takes you, step by step, from a WASP site that sends no mail to one that does: WebLingo Forum, the forum in
`Examples.wasp/WebLingoForum`, is the example throughout, but every step but sections 7 and 8, the forum's own pages, is
the same for any site built with WASP. The forum mails a newcomer a link to confirm their address, a member a link to
reset a forgotten password, watchers of a topic its replies, and whatever an administrator writes on its **Send mail**
page.

You will need:

- an administrator's account on the server the site runs on;
- a mail account or service that lets programs send through it by SMTP, with a user name and a password (section 2);
- the address the mail should come from, such as `forum@example.com`;
- for the forum, an administrator's account on the forum itself.

It takes about half an hour, most of it in the mail provider's pages. The names of buttons and menus are those the
providers used when this guide was written, December 2026; they change them now and then, so look for the nearest
match.

------

## 1. How it fits together

A WASP site does not deliver mail itself. It hands each message to a mail server, a **relay**, which delivers it to
the recipient's provider:

```text
the site (wasp) --SMTP, encrypted--> the relay: Gmail, Microsoft 365, a mail service --> the recipient's inbox
```

WASP signs in to the relay with a user name and a password, which you keep in a file outside the site (section 4), and
learns the relay's name and port from the site's configuration, `wasp.config` (section 5). WASP always encrypts the
connection: it refuses a server that offers no TLS, and checks the server's certificate.

------

## 2. Choose a relay

| Relay | Good for | What to know |
|---|---|---|
| **Gmail or Google Workspace** | trying it out; a small forum | Signs in with an *app password*, which needs 2-Step Verification. Sends from the account's own address unless you add another as "Send mail as". About 500 recipients a day for a personal Gmail account, about 2,000 messages a day for a Workspace account. |
| **A transactional mail service**: Amazon SES, SendGrid, Mailgun, Postmark, Brevo and others | a public site with many members | Made for mail a program sends. You prove you own your domain by adding DNS records they give you, then send from any address at it. Most have a free or cheap tier. |
| **Microsoft 365** | an organization that already has it | SMTP sign-in with a password must be turned on for the mailbox, and Microsoft is retiring it: read Microsoft's current documentation on "SMTP AUTH" before you choose it. |
| **Your organization's own mail server** | an organization that runs one | Ask its administrator for the values in section 3.4. |

Running a mail server of your own to deliver mail directly is not covered here: many providers block outgoing port 25,
and mail from an unknown server lands in spam.

------

## 3. Get the relay's settings

Whichever relay you choose, you come away with five things. Write them down, all but the password, which goes
straight into its file in section 4:

| Setting | Example |
|---|---|
| host | `smtp.gmail.com` |
| port | `587` |
| encryption | STARTTLS on port 587, the usual; TLS from the start on port 465 |
| user name | `forum@example.com` |
| password | the app password or SMTP password the provider gave you |

### 3.1 Gmail or Google Workspace

Google refuses an account's own password from a program. A program signs in with an **app password**: sixteen letters
made for it alone, which works only while the account has 2-Step Verification turned on.

1. **Workspace only: let the account turn on 2-Step Verification.** A Workspace account whose administrator has not
   allowed it sees "2-Step Verification is disabled for your account. Contact your admin". As the Workspace
   administrator, open the [Admin console](https://admin.google.com), go to **Security**, **Authentication**,
   **2-Step Verification**, tick **Allow users to turn on 2-Step Verification**, and click **Save**. It can take a few
   minutes to apply. A personal Gmail account skips this step.
2. **Turn on 2-Step Verification for the account that will send.** Signed in as that account, open
   [Google Account](https://myaccount.google.com), **Security**, **2-Step Verification**, and follow the steps: a
   phone number, or the Google app on a phone.
3. **Make an app password.** Open [App passwords](https://myaccount.google.com/apppasswords), type a name you will
   recognize, such as `WASP Forum`, and click **Create**. Google shows sixteen letters in four groups, once. Keep the
   page open until section 4 is done, and copy the letters **without the spaces**.
4. **Your settings:** host `smtp.gmail.com`, port `587`, STARTTLS, user name the account's full address, password the
   app password.

Good to know:

- Changing the account's Google password revokes its app passwords; make a new one then, and replace the old in its
  file (section 4).
- Google offers no app passwords to an account in its Advanced Protection Program, or whose 2-Step Verification uses
  security keys alone, or whose Workspace administrator turned them off.
- Mail the site sends through Gmail also appears in the account's **Sent** folder, which is a handy check.
- **The "From" address.** Gmail sends from the account's own address, or from an address you have added to the account
  under **Send mail as**; it replaces any other with the account's own. To send as, say, `forum@example.com` through
  `you@example.com`'s account: in Gmail, open **Settings** (the gear), **See all settings**, **Accounts** (**Accounts
  and Import** in a personal account), **Send mail as**, **Add another email address**, and confirm it as Gmail asks,
  usually by a link it mails to that address.
- A Workspace administrator can instead turn on Google's **SMTP relay service** (Admin console, **Apps**, **Google
  Workspace**, **Gmail**, **Routing**), which takes mail from any address at the organization's domains, for sites that
  send more than one account may.

### 3.2 A transactional mail service

The steps differ in their names from one service to another, but are the same in substance:

1. Sign up, and choose the region or plan the service asks for.
2. **Verify your domain**: the service gives you a few DNS records, for SPF and DKIM (section 10), to add at whoever
   hosts your domain's DNS. Once it has seen them, usually within an hour, it lets you send from any address at the
   domain.
3. **Make SMTP credentials**: find the service's SMTP page (often under **Settings**, **SMTP** or **SMTP relay**) and
   make a user name and a password for SMTP. These are not the password you sign in to its website with. Some use a
   fixed user name: SendGrid's is literally `apikey`, its password an API key.
4. Note its host and port from the same page: for example `smtp.sendgrid.net`, or Amazon SES's
   `email-smtp.<region>.amazonaws.com`, with port 587.
5. Some services start a new account in a **sandbox**, sending only to addresses you have verified, until you ask them
   to lift it; Amazon SES does. Ask before you open the site to the public.

### 3.3 Microsoft 365

Host `smtp.office365.com`, port `587`, STARTTLS, user name the mailbox's address. The mailbox must have **Authenticated
SMTP** turned on (Microsoft 365 admin center, **Users**, **Active users**, the user, **Mail**, **Manage email apps**),
and the organization's security defaults may forbid it. Microsoft is retiring sign-in by password for SMTP in favour of
OAuth, which the forum's configuration cannot give; check Microsoft's documentation for the date before relying on it.

### 3.4 Your organization's mail server

Ask its administrator for the host, the port, whether it uses STARTTLS (usually port 587) or TLS from the start
(usually port 465), and a user name and password for the site. If its certificate is one it made itself, which WASP
cannot check, ask for the certificate's SHA-256 **thumbprint** too; WASP's error names the thumbprint it was given,
which the administrator can confirm.

------

## 4. Keep the password outside the site

The password must never be in the site's own folder, where a mistake could serve it to anyone; WASP refuses to start a
site whose password file is inside it. Keep it in a folder beside the site's. In this guide the forum is installed in
`C:\WWW\forum` on Windows, its site in `C:\WWW\forum\site`, and in `/var/www/forum` on Linux.

### On Windows, under IIS

1. Make the folder `C:\WWW\forum\secrets`, beside `site`.
2. Open **Notepad**, paste the password and nothing else, and save it as `C:\WWW\forum\secrets\smtp.txt`, with **Save
   as type** set to **All files**, so that Notepad does not name it `smtp.txt.txt`. A line break after the password
   does no harm; a space does.
3. **Recommended: let only the site and administrators read it.** Find the site's application pool in **IIS Manager**,
   **Application Pools**; the forum's here is `wasp.forum`. Then, in PowerShell run as administrator:

   ```powershell
   icacls C:\WWW\forum\secrets /inheritance:r /grant:r "Administrators:(OI)(CI)F" "SYSTEM:(OI)(CI)F" "IIS AppPool\wasp.forum:(OI)(CI)R"
   ```

   This applies to the file already in the folder, and to any you add later. From then on, open the file with an
   editor run as administrator to change it.

### On Linux

The site runs as the user its service names (`User=` in its systemd unit, `www-data` in the WASP User Manual's
example):

```bash
sudo mkdir /var/www/forum/secrets
sudo nano /var/www/forum/secrets/smtp.txt
sudo chown -R root:www-data /var/www/forum/secrets
sudo chmod 750 /var/www/forum/secrets
sudo chmod 640 /var/www/forum/secrets/smtp.txt
```

In `nano`, paste the password, then press Ctrl+O, Enter and Ctrl+X to save and leave.

### Or in an environment variable

Instead of a file, the password may come from an environment variable of the site's process, `{ "env":
"FORUM_SMTP_PASSWORD" }` in section 5: under IIS, an **environment variable** of the site's application pool, or in
the site's `web.config`, within `<aspNetCore>`, `<environmentVariables>`; on Linux, systemd's `Environment=` or
`EnvironmentFile=`. A file is simpler to keep private, and is what this guide uses.

------

## 5. Tell the site about the relay: `wasp.config`

Open the site's `wasp.config`, in its folder (`C:\WWW\forum\site\wasp.config`), and add a `"mail"` section beside the
others. For Gmail, with the password file of section 4:

```json
{
  "databases": { "forum": "sqlite:../data/forum.db" },
  "files": { "write": ["../data/uploads"] },
  "log": { "file": "../data/logs/forum.log", "level": "warn" },
  "mail": {
    "default": {
      "host": "smtp.gmail.com",
      "port": 587,
      "user": "you@example.com",
      "password": { "file": "../secrets/smtp.txt" }
    }
  }
}
```

- `"default"` is the server mail goes through unless a page names another; the forum uses it.
- The password file's path is from `wasp.config`'s own folder: `../secrets/smtp.txt` is `C:\WWW\forum\secrets\smtp.txt`.
- Port 465 needs `"tls": "implicit"` as well; port 587 needs nothing more, STARTTLS being the default.
- A server whose certificate WASP cannot check needs `"thumbprint": "…"` (section 3.4).
- Keep `"log"`: it is where the site says why a mail could not be sent (section 9).
- Mind the JSON: a comma between sections, none after the last. A mistake stops the site from starting, with a message
  that says what is wrong.

The WASP User Manual (section 14) and the Standard Library Reference (section 31, `std:mail`) list every setting.

------

## 6. Restart the site

WASP reads `wasp.config` when the site starts, so restart it after changing the file:

- **Under IIS:** in **IIS Manager**, **Application Pools**, select the site's pool and click **Recycle**. Or, in
  PowerShell run as administrator:

  ```powershell
  & "$env:windir\system32\inetsrv\appcmd.exe" recycle apppool /apppool.name:"wasp.forum"
  ```

- **On Linux:** `sudo systemctl restart wasp-forum`, naming the site's service.
- **`wasp serve` in a console:** stop it with Ctrl+C and start it again.

Then open the site's front page to see that it started. The password file needs no restart: WASP reads it each time it
sends, so a new password in it is used at once.

------

## 7. The forum's own mail settings

As the forum's administrator, open **Administration**, **Settings**, and set:

- **Mail comes from**: the name and address the mail shows as its sender, such as `WASP Forum <forum@example.com>`. It
  must be an address the relay lets this account send as: with Gmail, the account's own or one added under **Send
  mail as** (section 3.1), with a mail service, one at a domain you verified.
- **The forum's address**: the address members reach the forum at, such as `https://forum.example.com`. The links in
  its mail lead there. Left empty, they lead to whatever address the request came to, which for a forum tried on its
  own server, `https://forum.wasp.localhost`, opens nowhere else.
- **A newcomer confirms their address first**: tick it once mail works, if newcomers should prove their address.

Click **Save**. Another WASP site sets its sender wherever its code calls `mail.send`, as `from`.

------

## 8. Send a test mail

1. In the forum, open **Administration**, **Send mail**.
2. In **To**, write an address of yours, best one at another provider than the relay's account, so that you see the
   mail as others will.
3. Give a subject and a line of text, and click **Send**.

"Sent to 1 recipient." means the relay took the mail. Within a minute or two it should be in that inbox: look in the
spam folder too, and check whom it says it is from. If it says the mail could not be sent, go to section 9.

Signing up as a new member with another of your addresses, in a private window, tries the mail a newcomer gets, and
its link to the forum.

------

## 9. If it does not arrive

### The site says it could not be sent

WebLingo Forum lists every mail it sent or tried to, with why one did not go, under **Administration**, **Mail sent**.
The site also writes why to its log, the file `wasp.config`'s `"log"` names, one a day, the date in its name:
`C:\WWW\forum\data\logs\forum-2026-12-01.log` for `"../data/logs/forum.log"`. Look for a line with `could not be
sent`:

| What the line says | What to do |
|---|---|
| `the configuration names no mail server` | `wasp.config` has no `"mail"` section, or the site was not restarted after it was added (section 6). |
| the server refused the sign-in, or a reply code beginning with 535 | The user name or the password is wrong: the user name is the full address; the app password has no spaces; a changed Google password or 2-Step Verification turned off revoked it (section 3.1). |
| it could not connect, or the connection timed out | Check the host and the port. A firewall may block the server's outgoing port 587: on Windows, `Test-NetConnection smtp.gmail.com -Port 587` in PowerShell says whether it gets through; on Linux, `nc -vz smtp.gmail.com 587`. |
| something about TLS or a certificate | Port 465 needs `"tls": "implicit"`; a certificate WASP cannot check needs its `"thumbprint"` (section 3.4). |
| the password file could not be read | The path is from `wasp.config`'s folder; the site's account must be able to read the file (section 4). |
| a reply code beginning with 550, or "sender" or "from" refused | The relay will not send from the "Mail comes from" address: use one it allows (section 7). |

Fix it, restart the site where you changed `wasp.config`, and send the test again.

### The site says it was sent, but nothing came

- Look in the spam folder, and wait a few minutes: some providers hold mail from a new sender for a while.
- Look at the relay's own record: Gmail's **Sent** folder, or the mail service's activity log, which shows whether the
  recipient's provider took the mail or refused it, and why.
- Check the address you wrote in **To**.
- Mail from your own domain that lands in spam, or is refused, needs the records of section 10.

------

## 10. Make mail from your domain trusted

Receivers check that a mail's sender is allowed to send for its domain. Since 2024, Gmail and Yahoo want SPF or DKIM
from every sender, and all three from those who send them thousands of mails a day, and refuse or mark as spam what
lacks them. Each is a DNS record at whoever hosts your domain's DNS; the relay tells you
what to put in them.

| Record | What it says | Example, for Google Workspace |
|---|---|---|
| **SPF** | which servers may send mail for the domain | a TXT record on `example.com`: `v=spf1 include:_spf.google.com ~all` |
| **DKIM** | a key the relay signs each mail with | made in the Admin console, **Apps**, **Google Workspace**, **Gmail**, **Authenticate email**, then added as the TXT record it shows, and turned on there |
| **DMARC** | what receivers should do with mail that fails the other two, and where to report it | a TXT record on `_dmarc.example.com`: `v=DMARC1; p=none; rua=mailto:postmaster@example.com` |

A domain has one SPF record: where it sends through more than one relay, join them in it, `v=spf1
include:_spf.google.com include:sendgrid.net ~all`. Start DMARC at `p=none`, which only reports, and tighten it once
the reports show all your mail passing. WASP signs nothing itself: the relay adds DKIM. With a personal Gmail address
as the sender, Google takes care of all three.

------

## 11. Checklist

- [ ] A relay chosen, and its host, port, user name and password in hand (sections 2 and 3).
- [ ] Gmail or Workspace: 2-Step Verification on, an app password made, and the "From" address added under **Send mail
      as** where it is not the account's own.
- [ ] The password in a file outside the site, readable by the site's account alone (section 4).
- [ ] A `"mail"` section and a `"log"` in `wasp.config` (section 5).
- [ ] The site restarted (section 6).
- [ ] The forum's **Mail comes from** and **The forum's address** set (section 7).
- [ ] A test mail sent and received, from the right address, with links that open (section 8).
- [ ] SPF, DKIM and DMARC for a domain of your own (section 10).
