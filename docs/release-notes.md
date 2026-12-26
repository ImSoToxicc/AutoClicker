First public release.

**Download `AutoClicker.exe` below, put it in a folder of its own, and run it.** Nothing to install, apart from the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) (x64) if Windows asks for it. Windows 11, 64-bit (Windows 10 should work but has not been tested). The interface is in English or French, following Windows; you can change it in *Settings*.

**What to expect on first launch**

- The program is not signed with a paid certificate, so Windows SmartScreen may say "Windows protected your PC". Check the file first (below), then choose *More info*, *Run anyway*.
- Some antivirus programs are wary of any auto-clicker, because it listens for global shortcuts and simulates input. The source is here for you to read, or to build yourself.

**Check your download**

The file is built from this source by GitHub Actions, not on someone's PC.

```powershell
Get-FileHash AutoClicker.exe        # compare with SHA256SUMS.txt
gh attestation verify AutoClicker.exe --repo ImSoToxicc/AutoClicker
```

Please do not use it in online games with anti-cheat: it can get your account banned.
