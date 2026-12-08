# راهنمای اجرای فاز صفر WireSock Secure Connect

آزمایش را روی ماشین مجازی تمیز ویندوز ۱۰ یا ۱۱ با PowerShell 7.4 یا بالاتر انجام دهید. از یک حساب استاندارد ویندوز، یک پیکربندی آزمایشی تک‌همتا و یک سرور WireGuard در اختیار خودتان استفاده کنید. نسخهٔ ویندوز، معماری، نسخهٔ فایل CLI و وضعیت هر آزمایش را ثبت کنید. فایل پیکربندی، خروجی خام CLI و کلیدها را در گزارش قرار ندهید.

## نصب بی‌صدا و نیاز به راه‌اندازی مجدد

بستهٔ ۳٫۸٫۲٫۱ را برای معماری سیستم‌عامل از صفحهٔ رسمی بگیرید. اسکریپت ابتدا SHA-256 و Authenticode را بررسی می‌کند. پس از نمایش ناشر امضاکننده، نسخه، اندازه، منبع، شرایط استفاده و اطلاعات Sentry، تنها با ورود `INSTALL` فایل را با UAC و گزینهٔ مستند `/quiet` اجرا می‌کند. اسکریپت دستور راه‌اندازی مجدد صادر نمی‌کند. رفتار خود نصب‌کننده باید مشاهده شود. [دانلود رسمی](https://wiresock.net/wiresock-secure-connect/download) · [راهنمای نصب](https://wiresock.net/documentation/wiresock-secure-connect/how-to-setup.html) · [EULA](https://wiresock.net/license/wiresock_eula)

```powershell
.\Phase0\Probe-Installer.ps1 -InstallerPath 'C:\Downloads\WireSock-installer.exe'
```

کد خروج، نمایش یا عدم نمایش رابط پس از UAC، و راه‌اندازی مجدد واقعی را جداگانه ثبت کنید. طبق قرارداد Windows Installer، کد `3010` یعنی راه‌اندازی مجدد لازم است و `1641` یعنی آغاز شده است. تفسیر این کدها برای فایل اجرایی WireSock باید روی ویندوز بررسی شود. با کد `0` نیز بلافاصله آزمون وضعیت CLI را اجرا کنید. در صورت نیاز، پس از راه‌اندازی مجدد همان آزمون را تکرار کنید. برای بررسی وابستگی .NET Desktop Runtime 10، در صورت امکان از دو اسنپ‌شات تمیز، یکی با Runtime و دیگری بدون آن، استفاده کنید. [کدهای Windows Installer](https://learn.microsoft.com/en-us/windows/win32/msi/error-codes)

## ثبت‌نام یا کلید در اولین اجرا

در اولین ورود با حساب استاندارد، رابط WireSock را باز کنید و وجود یا عدم وجود درخواست اجباری حساب، ایمیل یا کلید مجوز را ثبت کنید. سپس بررسی کنید که وارد کردن و برقراری اتصال آزمایشی بدون آن‌ها ممکن باشد. مستندات، صفحه و فرمان‌های مدیریت کلید مجوز را برای Pro معرفی می‌کنند. [مجوزها](https://wiresock.net/documentation/wiresock-secure-connect/licensing.html)

## کارکرد CLI بدون دسترسی مدیر

مسیر واقعی فایل نصب‌شده را جایگزین کنید. آزمون اول فقط `status` را اجرا می‌کند. آزمون مسیریابی بعدی، وارد کردن، صادر کردن، اتصال، قطع اتصال و حذف پروفایل آزمایشی را با همان حساب می‌سنجد. مشاهدهٔ وضعیت معتبر حاکی از پاسخ‌گویی CLI به درخواست وضعیت است. اگر قالب خروجی ناشناخته بود، آن را محلی بررسی کنید و نتیجه را ثبت کنید. [مرجع CLI](https://wiresock.net/documentation/wiresock-secure-connect/wiresock-connect-cli.html)

```powershell
$cli = 'C:\path\to\wiresock-connect-cli.exe'
.\Phase0\Probe-WireSock.ps1 -CliPath $cli
```

## حفظ AllowedApps و اعمال مسیریابی تفکیک‌شده

در ماشین مجازی، اتصال خودکار، قواعد سراسری WireSock و سایر VPNها را خاموش کنید. فایل آزمایشی باید یک `[Interface]` و یک `[Peer]`، بدون hook یا افزونه، داشته باشد و `AllowedIPs` مقصد آزمون را پوشش دهد. نشانی HTTPS را با سرویسی تحت کنترل خود عوض کنید که فقط IP مبدأ را به‌صورت متن برمی‌گرداند. IP خروجی مورد انتظار VPN را از سمت سرور مشخص کنید. مقادیر زیر نمونه‌اند.

```powershell
$params = @{
    CliPath       = $cli
    ConfigPath    = 'C:\Lab\wireguard.conf'
    IpEchoUrl     = 'https://echo.example.test/ip'
    ExpectedVpnIp = '203.0.113.20'
}
.\Phase0\Probe-WireSock.ps1 @params
```

`AllowlistRoundTrip` نشان می‌دهد مقادیر پس از import و export حفظ شده‌اند. WireSock می‌تواند در خروجی پیشوند را حذف کند و همچنان قاعده را حفظ کند. نتیجهٔ `ExactApp` باید IP خروجی VPN و `Control` باید IP مستقیم قبل از اتصال را نشان دهد. `ConnectConfirmed` و `DisconnectConfirmed` بر اساس `status` ثبت می‌شوند. برای IPv6 آزمون را با `-IpFamily 6`، IP خروجی IPv6 و مقصد قابل دسترسی در هر دو مسیر تکرار کنید. [پارامترهای پیشرفته](https://wiresock.net/documentation/wiresock-secure-connect/advanced-parameters.html)

## شمول زیرپوشه‌ها

همان اجرا مسیر دارای فاصله و نویسهٔ فارسی را با سه پردازه مقایسه می‌کند. `FolderRoot` در ریشهٔ پوشه و `Subfolder` در زیرپوشه باید از VPN خارج شوند. `Control` در پوشهٔ هم‌نام با پسوند متفاوت باید مستقیم بماند. این آزمایش، شمول زیرپوشه و مرز نام پوشه را جداگانه مشخص می‌کند.

## مسیریابی DNS

یک دامنهٔ آزمایشی با ثبت درخواست در اختیار داشته باشید. قبل از اتصال، در زمان اتصال با `-PauseForDnsAndSystem` و بعد از قطع، دستور زیر را اجرا کنید. هر بار یک نام یکتا استفاده می‌شود. مجموعهٔ آزمون را یک بار با `DNS =` و یک بار با نسخه‌ای از پیکربندی آزمایشی بدون آن انجام دهید.

```powershell
$suffix = 'dns.example.test'
$name = "probe-$([guid]::NewGuid().ToString('N')).$suffix."
Resolve-DnsName -Name $name -Type A -DnsOnly -NoHostsFile
```

برای هر نام، مقصد پرس‌وجو و مشاهدهٔ آن را روی مسیر مستقیم ماشین مجازی و سمت VPN مقایسه کنید. پاسخ موفق به‌تنهایی مسیر بسته را مشخص نمی‌کند. اگر حالت DNS رمزگذاری‌شدهٔ ویندوز فعال است، آن را در نتیجه ثبت کنید و مسیر اتصال به resolver را هم بررسی کنید. مستندات WireSock رفتار DNS ویندوز را سراسری توصیف می‌کنند و می‌گویند نبود `DNS =` می‌تواند مسیر DNS را به قواعد معمول واگذار کند. [راهنمای مسیریابی برنامه](https://wiresock.net/documentation/guide/route-one-app-through-wireguard-windows.html) · [راهنمای DNS محلی](https://wiresock.net/documentation/guide/local-resources-unavailable.html)

## مسیریابی پردازهٔ System

از یک مقصد SMB آزمایشی تحت کنترل خود و قابل‌دسترسی از هر دو مسیر استفاده کنید. هنگام مکث، با نشانی عددی و از یک نشست تازه به یک فایل آزمایشی فقط‌خواندنی دسترسی بگیرید. مبدأ اتصال TCP/445 را در سمت سرور یا مسیر آزمایش ثبت کنید. برای جلوگیری از استفادهٔ مجدد از اتصال SMB، اجراهای مقایسه‌ای را از اسنپ‌شات یکسان و بدون نشست SMB باز آغاز کنید.

```powershell
Test-Path -LiteralPath '\\192.0.2.50\Lab\marker.txt'
```

ابتدا خط مبنا را بدون VPN ثبت کنید. سپس آزمون را با `-PauseForDnsAndSystem` و بار دیگر با `-PauseForDnsAndSystem -IncludeSystem` اجرا کنید. تغییر مسیر را با مشاهدهٔ شبکه یا گزارش سرور تأیید کنید. مستندات WireSock، ترافیک Mobile Hotspot و دسترسی به پوشه‌های اشتراکی را نمونه‌های ترافیک منتسب به `system` معرفی می‌کنند. روی میزبان دارای Mobile Hotspot می‌توان همین مقایسه را با IP خروجی دستگاه متصل انجام داد. [راهنمای System و Mobile Hotspot](https://wiresock.net/documentation/guide/share-vpn-connection-via-wifi-hotspot.html)

## آزمون‌های محلی و پاک‌سازی

```powershell
pwsh -NoProfile -File ./Phase0/Test-Probes.ps1
```

آزمون‌های محلی، نحو PowerShell، تولید پیکربندی، خواندن قاعدهٔ صادرشده، تشخیص وضعیت، حفظ آرگومان‌های فارسی و خاتمهٔ پردازهٔ زمان‌گذشته را بررسی می‌کنند. اگر اجرای ویندوزی به‌صورت اجباری متوقف شد، از صفحهٔ WireSock اتصال آزمایشی را قطع کنید، پروفایل همان اجرا با پیشوند `WireSockPhase0_` را پاک کنید و پوشهٔ متناظر را از `%LOCALAPPDATA%` حذف کنید. اسکریپت در پایان عادی و خطاهای قابل مدیریت پاک‌سازی را انجام می‌دهد.
