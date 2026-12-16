# YTSaver web

The Neocities frontend uses the existing /assets/site.css from dolente.se. Set the endpoint constant in site/ytsaver/index.html to the HTTPS origin of the API, with no trailing slash. Upload that file to /ytsaver/index.html and site/index.html to the site root.

Build the Linux x64 container from the repository root with web/server/Dockerfile. It shares the desktop media and tool services, prepares verified binaries at image build time, and runs unprivileged. Set PORT (default 8080) and SITE_ORIGIN (default https://dolente.se). Use HTTPS and a single instance. Health check GET /health.

POST /save accepts a YouTube video ID, format (MP4, WebM, MP3) and height (360, 480, 720, 1080). It streams progress as newline-delimited JSON. The final key is valid for one GET /file/{key} and expires after three minutes. Files are deleted after transfer or expiration. No database or credentials are required.

One job runs at a time. Requests are limited globally to 12 per minute, with 10 minutes of source duration, 8 minutes processing and 200 MB per result. Set provider spending limits and monitor bandwidth before public use. CORS is not authentication. Hosting networks may be refused by YouTube. The server does not use account cookies.
