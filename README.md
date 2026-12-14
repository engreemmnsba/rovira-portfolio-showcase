# rovira.dev: Portfolio Site and Admin Panel

**My company's live website: a bilingual portfolio where clients can see the apps, download them, and get in touch, with a private admin panel so I can update everything without touching code.**

**Live:** [https://rovira.dev](https://rovira.dev)

![Admin panel: the projects list](docs/admin-panel.png)

> العربية: [README.ar.md](README.ar.md)

> This repository is a showcase. The full source is private and is available on request for interviews: **reem.mns.ba@gmail.com**. The [`samples/`](samples) folder holds real files from the project. Server addresses, users and secrets are not included.

## At a glance

| | |
|---|---|
| **What** | Public portfolio + CV + app downloads, and an admin panel to manage all of it |
| **Stack** | ASP.NET Core MVC (.NET 10), EF Core + SQLite, BCrypt, ImageSharp |
| **Hosting** | Linux server: Kestrel on localhost, nginx reverse proxy with Let's Encrypt, systemd, Cloudflare DNS |
| **Delivery** | GitHub Actions deploys every push to `main`, with a health check |
| **My role** | Everything: design, code, server setup, deployment |

## The problem

As a freelancer I need one place that shows clients real work, not just screenshots:

- Clients want to try an app: download the Android APK or a desktop build, or open the store page.
- Every app on Google Play needs public privacy and account-deletion pages.
- I need to add projects, images, files and CV changes quickly, from a browser, without a redeploy.
- The admin panel is on the public internet, so the login must be safe even though it has only one user.

## What the site does

- **Public site (Arabic / English).** Home, works with a details page for each project, CV with a PDF download, and a contact form that sends email. The language choice is kept in a cookie, and there is a `sitemap.xml`.
- **App downloads.** Each project can have files for Android, Windows, iOS and Web, plus store and external links. Files are served with range requests, so large downloads can resume.
- **Product pages.** Privacy and delete-account pages for the apps, and client landing pages on their own subdomains served by the same app.
- **Admin panel** (on its own subdomain). Projects, skills, experiences, site settings, file and image uploads. Uploaded images are converted to WebP in two sizes.
- **Audit log.** Logins, failed logins, password resets and uploads are recorded.

## Engineering highlights

### 1. Running correctly behind a reverse proxy
- **Problem:** Behind nginx, the app saw every request as plain HTTP from `127.0.0.1`. Form posts in the admin panel failed with **HTTP 400** (anti-forgery), and redirects and cookies used the wrong scheme.
- **Decision:** Kestrel listens only on `127.0.0.1:5080`, so it can't be reached from the internet directly. The app trusts `X-Forwarded-For` and `X-Forwarded-Proto` from the local proxy, and nginx sends `Host`, `X-Forwarded-*` and the real scheme. In production the listen URL comes from config or `ASPNETCORE_URLS`, and Data Protection keys are saved to disk so login cookies stay valid after a restart or deploy.
- **Result:** Admin forms, HTTPS redirects and cookies work the same behind the proxy as on a dev machine. → [`Program.cs`](samples/Program.cs), [`nginx-rovira.conf`](samples/nginx-rovira.conf)

### 2. A safe single-admin login
- **Problem:** One admin account on a public site is an easy target, and a default password left in code is a common mistake.
- **Decision:**
  - No default password. The first admin is created only from a **BCrypt hash** given by an environment variable. A small project tool generates the hash (work factor 12).
  - The login is rate-limited (8 tries per 10 minutes per IP), protected by anti-forgery tokens, and only redirects back to local URLs. Failed logins are audited.
  - Password reset tokens are 32 random bytes. Only their **SHA-256 hash** is stored. They expire after 30 minutes and are single-use, and using one cancels the others. The reply is the same whether the email exists or not.
- **Result:** No secret lives in the repo, and the login resists brute force and account guessing. → [`AdminAuth.cs`](samples/AdminAuth.cs)

### 3. A BCrypt hash that systemd kept breaking
- **Problem:** The correct password was rejected in production. A BCrypt hash contains `$`, and systemd's `Environment=` treats `$` as the start of a variable, so the hash was silently cut.
- **Decision:** Secrets go in a separate drop-in env file, not in the unit file or git, and every `$` in the hash is escaped as `$$`.
- **Result:** The admin login works after every deploy, and the fix is written down for next time. → [`rovira.service`](samples/rovira.service)

### 4. Uploads that can't touch the web root
- **Problem:** The admin uploads large APKs and desktop builds. Saving them under `wwwroot` with their original names risks overwriting files or serving something unexpected.
- **Decision:** The size limit and extension allow-list come from configuration. Files are saved under `App_Data` (outside the web root) with a random GUID name, and names containing `..` are refused. Each upload is recorded in the database and the audit log. Downloads go through a controller that looks up the record and streams the file with range support and the original display name.
- **Result:** Large app builds can be published from the browser without exposing the file system. → [`FileUploads.cs`](samples/FileUploads.cs)

### 5. One-push deploys that keep the data
- **Problem:** Manual deploys (publish on Windows, copy with `scp`, `rsync`, fix owners, restart) were slow, and a mistake could wipe the database or uploaded files.
- **Decision:** A GitHub Actions workflow publishes the app, then connects over SSH with strict host-key checking, using a key that is deleted at the end of the run. It rsyncs into the app folder but **excludes `App_Data`** (database, uploads, keys, CV) and old downloads. It fixes owners, restarts the systemd service, and checks the home page and the app pages until they respond. If they don't, it prints the service status and fails. Only one deploy runs at a time.
- **Result:** A push to `main` goes live without manual steps, and the deploy never overwrites the server's data. → [`deploy.yml`](samples/deploy.yml)

## Tech stack

- **Backend:** ASP.NET Core MVC on .NET 10, C#, cookie authentication, rate limiting
- **Data:** SQLite with Entity Framework Core (migrations and seed on startup)
- **Libraries:** BCrypt.Net-Next, SixLabors.ImageSharp
- **Server:** Ubuntu, nginx + Let's Encrypt (Certbot), systemd, Cloudflare DNS
- **Delivery:** GitHub Actions over SSH

## Code samples

Files in [`samples/`](samples) are copied from the real project with a short header. Some combine excerpts from several files, as noted in their headers. Placeholders replace server details and one client subdomain.

| File | Shows |
|---|---|
| [`Program.cs`](samples/Program.cs) | Production setup: forwarded headers, fixed listen URL, persisted keys, auth, rate limits |
| [`AdminAuth.cs`](samples/AdminAuth.cs) | BCrypt login, hashed one-time reset tokens, no default password |
| [`FileUploads.cs`](samples/FileUploads.cs) | Upload limits, safe storage, range-enabled downloads |
| [`deploy.yml`](samples/deploy.yml) | GitHub Actions auto-deploy with health check |
| [`nginx-rovira.conf`](samples/nginx-rovira.conf) | Reverse proxy for the site and the admin subdomain |
| [`rovira.service`](samples/rovira.service) | systemd unit, with secrets kept out of it |

## My role

I designed, built, host and maintain the site myself: the code, the admin panel, the server (nginx, TLS, systemd, DNS) and the deployment pipeline.

**Reem Mansour**, Full-Stack Software Engineer · [rovira.dev](https://rovira.dev) · [LinkedIn](https://linkedin.com/in/reem-mansour-a76938247) · reem.mns.ba@gmail.com
