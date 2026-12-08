# RouteDesk

برنامهٔ ویندوز برای مسیریابی شخصی بازی‌ها و برنامه‌ها از طریق یک سرور WireGuard. RouteDesk از WireSock Secure Connect برای اتصال استفاده می‌کند. برای اتصال، فایل `.conf` یا متن پیکربندی سرور خودتان را لازم دارید.

[دریافت آخرین نسخهٔ ویندوز](https://github.com/hosseinpv1379/RouteDesk/releases/latest) · [دسترسی به کد با مجوز MIT](LICENSE) · [English quick start](#quick-start)

## استفاده

داشبورد اتصال، پروفایل انتخاب‌شده، نشانی خروجی تونل و تعداد مسیرها را کنار هم نشان می‌دهد. دکمهٔ اصلی با توجه به وضعیت، به انتخاب پروفایل، انتخاب برنامه‌ها، اتصال یا قطع اتصال هدایت می‌کند. پوستهٔ روشن و زبان انگلیسی از تنظیمات در دسترس‌اند.

بخش «آمار اتصال» RTT را با پینگ ICMP به میزبان سرور پروفایل می‌سنجد. RTT تا سرور بازی ممکن است متفاوت باشد و در صورت پاسخ‌ندادن میزبان، «بدون پاسخ» نمایش داده می‌شود. در حالت آداپتور مجازی، دریافت و ارسال حدوداً هر ثانیه از شمارنده‌های همان آداپتور خوانده می‌شوند و نمودار ۴۵ ثانیهٔ اخیر نمایش داده می‌شود. «مصرف این بازه» از شروع اندازه‌گیری حساب می‌شود. مجموع اندازه‌گیری‌شده برای هر پروفایل در برنامه ذخیره می‌شود. در حالت شفاف، شمارندهٔ جداگانهٔ تونل در دسترس نیست. برای نمایش سرعت و مصرف خود تونل، آداپتور مجازی را در تنظیمات فعال کنید و دوباره وصل شوید. [حالت‌های تونل](https://wiresock.net/documentation/wiresock-secure-connect/virtual-adapter-mode.html)

1. در پوشهٔ [product](product)، فایل اجرایی مناسب ویندوز خود را باز کنید. برای بیشتر رایانه‌های Intel و AMD، فایل `RouteDesk-win-x64.exe` مناسب است. نسخه‌های ARM64 و x86 نیز جداگانه ارائه شده‌اند.
2. اگر WireSock Secure Connect نسخهٔ ۳٫۸٫۲٫۱ یا بالاتر نصب نیست، بستهٔ رسمی ۳٫۸٫۲٫۱ متناسب با معماری ویندوز را کنار فایل اجرایی RouteDesk بگذارید. اگر .NET Desktop Runtime 10 نصب نیست، فایل نصب آفلاین نسخهٔ ۱۰٫۰٫۱۵ را هم در همان پوشه بگذارید. نام فایل‌ها مهم نیست. RouteDesk هنگام باز شدن بسته‌های لازم را با هش و Authenticode بررسی می‌کند و برای کل نصب یک‌بار تأیید می‌گیرد. پس از تأیید، در صورت نیاز ابتدا Runtime و سپس WireSock نصب می‌شود. ویندوز ممکن است برای هر نصب تأیید UAC جداگانه بخواهد. اگر راه‌اندازی مجدد لازم شد، پس از آن RouteDesk را دوباره باز کنید. [دانلود دستی WireSock](https://wiresock.net/wiresock-secure-connect/download) · [دانلود دستی Desktop Runtime](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) · [مجوز WireSock](https://wiresock.net/license/wiresock_eula)
3. فایل یا متن WireGuard را وارد کنید. در «مسیریابی برنامه‌ها» فایل اجرایی یا پوشه را اضافه کنید. برای بازی‌هایی که لانچر یا چند فایل اجرایی مختلف دارند، می‌توانید پوشهٔ بازی و فایل اجرایی لانچر را به‌عنوان موارد جداگانه اضافه کنید.
4. روی «وصل شو» بزنید. تغییر قواعد مسیریابی در اتصال بعدی اعمال می‌شود. در صورت باقی‌ماندن قفل شبکه، «بازگردانی اینترنت» فرمان بازنشانی WireSock را اجرا می‌کند.

پروفایل انتخاب‌شده، فهرست‌ها، حالت مسیریابی، زبان، پوسته و سایر گزینه‌ها در `%LOCALAPPDATA%\RouteDesk` ذخیره می‌شوند. متن پیکربندی با DPAPI به همان حساب ویندوز وابسته است. خروجی دستی `.conf` برای انتقال شامل کلید به‌شکل متن ساده است. کمینه‌کردن پنجره برنامه را در سینی نگه می‌دارد. اتصال WireSock مستقل از پنجره است و بستن RouteDesk آن را قطع نمی‌کند. برای اتصال خودکار پس از باز کردن برنامه، گزینهٔ مربوط را در تنظیمات فعال کنید.

نسخهٔ رایگان WireSock برای استفادهٔ شخصی، آموزشی و غیرانتفاعی است. ارسال گزارش خرابی به Sentry در WireSock به‌طور پیش‌فرض فعال است و از داخل WireSock می‌توانید آن را خاموش کنید. [شرایط و حریم خصوصی WireSock](https://wiresock.net/license/wiresock_eula)

رابط اتصال، پیام‌های خطا و آیکون سینی RouteDesk همگی در خود برنامه‌اند. RouteDesk رابط گرافیکی WireSock را باز نمی‌کند و فرمان‌های سرویس را در پس‌زمینه اجرا می‌کند. نصب رسمی همچنان در ویندوز ثبت می‌شود. اگر قبلاً اجرای رابط جداگانهٔ WireSock هنگام ورود را فعال کرده‌اید، گزینهٔ `Start app on sign-in` را در تنظیمات همان برنامه خاموش کنید و `Exit app` را از منوی سینی آن بزنید. [تنظیمات اجرای خودکار](https://wiresock.net/documentation/wiresock-secure-connect/general-settings.html) · [خروج از رابط مستقل](https://wiresock.net/documentation/wiresock-secure-connect/connect.html)

## ساخت نسخه

GitHub پس از هر پوش روی شاخهٔ `main` آزمون‌ها را اجرا می‌کند و فایل‌های مستقل ویندوز برای x64، ARM64 و x86 را در **Artifacts** قرار می‌دهد. پوش یک تگ هم‌نام با نسخهٔ پروژه، مانند `v0.3.0`، همان فایل‌ها را در **Releases** منتشر می‌کند. پوشهٔ محلی `product` با Git دنبال نمی‌شود. [ساخت‌های GitHub Actions](https://github.com/hosseinpv1379/RouteDesk/actions/workflows/build-windows.yml) · [نسخه‌های منتشرشده](https://github.com/hosseinpv1379/RouteDesk/releases)

با نسخهٔ SDK تعیین‌شده در [global.json](global.json) و PowerShell 7.4 یا بالاتر، از ریشهٔ پروژه اجرا کنید.

```powershell
dotnet run --project Tests/Tests.csproj -c Release
pwsh -NoProfile -File ./Build-Product.ps1
```

این اسکریپت فایل‌های اجرایی مستقل و `SHA256SUMS.txt` را در `product` به‌روز می‌کند. پارامتر `-Runtime win-x64` فقط یک معماری را می‌سازد. فایل اجرایی RouteDesk برای اجرا روی رایانهٔ مقصد به نصب جداگانهٔ .NET Desktop Runtime نیاز ندارد. نصب خودکار WireSock فقط از بسته‌های رسمی محلی استفاده می‌کند. [راهنمای نصب آفلاین WireSock](https://wiresock.net/documentation/wiresock-secure-connect/how-to-setup.html#offline-installer)

برای ساخت نصب‌کنندهٔ اختیاری RouteDesk در ویندوز، پس از ساخت هر سه خروجی، `installer/RouteDesk.iss` را با Inno Setup کامپایل کنید. برای نسخهٔ امضاشده، فایل‌های اجرایی را پیش از ساخت نصب‌کننده امضا کنید، ابزار امضای `RouteDeskSign` را در Inno Setup پیکربندی کنید و هنگام کامپایل `/DUseSigning` را بدهید. حذف RouteDesk از این بسته، خود WireSock یا داده‌های پروفایل کاربر را حذف نمی‌کند.

[آزمون‌های مستقل فاز صفر](Phase0/README.md) برای بررسی نصب روی ویندوز و مسیر واقعی ترافیک در دسترس‌اند.

## مجوز

کد و مستندات RouteDesk تحت [مجوز MIT](LICENSE) منتشر می‌شوند. مجوز و اطلاعیه‌های کتابخانه‌های همراه در [ThirdPartyNotices](ThirdPartyNotices) آمده‌اند. WireSock Secure Connect جداگانه با مجوز ناشر نصب می‌شود. [مجوز WireSock](https://wiresock.net/license/wiresock_eula)

## Quick start

1. Download the executable for your Windows architecture from [Releases](https://github.com/hosseinpv1379/RouteDesk/releases/latest). For most Intel and AMD PCs, choose `RouteDesk-win-x64.exe`.
2. If WireSock is missing, put the official WireSock Secure Connect 3.8.2.1 installer beside RouteDesk. If Windows lacks .NET Desktop Runtime 10, place the 10.0.15 offline installer there as well. RouteDesk verifies both installers and asks before running them. [WireSock installer](https://wiresock.net/wiresock-secure-connect/download) · [.NET Desktop Runtime](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)
3. Import your WireGuard configuration, select the apps or folders to route, and connect. You can switch to English in Settings.

RouteDesk source is [MIT licensed](LICENSE). WireSock is a separate component governed by its [publisher’s EULA](https://wiresock.net/license/wiresock_eula).
