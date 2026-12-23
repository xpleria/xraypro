# Demo in a web browser

classification: [ATTN-PUBLIC]

- **Scope:** How do I see the library's products in a web page?
- **Keywords:** sample, demo, web, MTI, weather, radar aircraft
- **Status:** active
- **Updated:** 2026-12-23
- **Sources:** [DemoApp.cs](DemoApp.cs), [page.html](page.html)

## Run

With the .NET SDK named in `global.json`, from the root of the repository, on Windows or Linux:

```text
dotnet run -c Release --project samples/Xpleria.Xraypro.Demo
```

Then open <http://127.0.0.1:5080>. The program listens on this machine only; `--urls <address>` changes that.

## What it shows so far

A radar aircraft on its track, air targets as plots and tracks, and weather, with the credits and notices of each. No data are needed. Radar images, ground and sea targets and PPI are not built yet.
