# RouteDesk

برنامهٔ ویندوز برای مسیریابی شخصی بازی‌ها و برنامه‌ها از طریق یک سرور WireGuard. RouteDesk از WireSock Secure Connect برای اتصال استفاده می‌کند. برای اتصال، فایل `.conf` یا متن پیکربندی سرور خودتان را لازم دارید.

[دریافت آخرین نسخهٔ ویندوز](https://github.com/hosseinpv1379/RouteDesk/releases/latest) · [دسترسی به کد با مجوز MIT](LICENSE) · [English quick start](#quick-start)

## استفاده

داشبورد اتصال، پروفایل انتخاب‌شده، نشانی خروجی تونل و تعداد مسیرها را کنار هم نشان می‌دهد. دکمهٔ اصلی با توجه به وضعیت، به انتخاب پروفایل، انتخاب برنامه‌ها، اتصال یا قطع اتصال هدایت می‌کند. پوستهٔ روشن و زبان انگلیسی از تنظیمات در دسترس‌اند.

در «آمار اتصال»، سرعت دریافت و ارسال تقریباً هر ثانیه از شمارنده‌های آداپتور مجازی به‌روز می‌شود و نمودار ۴۵ ثانیهٔ اخیر را نشان می‌دهد. مقدار مصرف از شروع اندازه‌گیری محاسبه و مجموع آن برای هر پروفایل ذخیره می‌شود. «تأخیر تونل» زمان برقراری یک اتصال TCP از داخل WireGuard تا مقصد آزمون است. برنامه ابتدا مقصدهای DNS مسیریابی‌شدهٔ پروفایل را امتحان می‌کند و سپس در صورت دسترسی از داخل تونل، Cloudflare را می‌آزماید. مقصد اندازه‌گیری با مکث روی عدد تأخیر دیده می‌شود. آداپتور مجازی برای تنظیمات جدید پیش‌فرض است. اگر اتصال فعلی در حالت شفاف است، از همان بخش می‌توانید آداپتور مجازی را فعال کنید و دوباره وصل شوید. [حالت‌های تونل](https://wiresock.net/documentation/wiresock-secure-connect/virtual-adapter-mode.html)

1. در [Releases](https://github.com/hosseinpv1379/RouteDesk/releases/latest) یا پوشهٔ ساخت محلی `product`، فایل `RouteDesk-Setup.exe` را باز کنید. در صفحهٔ **Select Destination Location** با **Browse** پوشهٔ نصب را انتخاب کنید. نصب‌کننده معماری ویندوز را تشخیص می‌دهد و RouteDesk را به منوی Start و فهرست برنامه‌های نصب‌شده اضافه می‌کند. فایل‌های مستقل `RouteDesk-win-*.exe` هم برای اجرای مستقیم در دسترس‌اند.
2. اگر WireSock Secure Connect نسخهٔ ۳٫۸٫۲٫۱ یا بالاتر نصب نیست، بستهٔ رسمی ۳٫۸٫۲٫۱ متناسب با معماری ویندوز را کنار فایل اجرایی RouteDesk بگذارید. اگر .NET Desktop Runtime 10 نصب نیست، فایل نصب آفلاین نسخهٔ ۱۰٫۰٫۱۵ را هم در همان پوشه بگذارید. نام فایل‌ها مهم نیست. RouteDesk هنگام باز شدن بسته‌های لازم را با هش و Authenticode بررسی می‌کند و برای کل نصب یک‌بار تأیید می‌گیرد. پس از تأیید، در صورت نیاز ابتدا Runtime و سپس WireSock نصب می‌شود. ویندوز ممکن است برای هر نصب تأیید UAC جداگانه بخواهد. اگر راه‌اندازی مجدد لازم شد، پس از آن RouteDesk را دوباره باز کنید. [دانلود دستی WireSock](https://wiresock.net/wiresock-secure-connect/download) · [دانلود دستی Desktop Runtime](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) · [مجوز WireSock](https://wiresock.net/license/wiresock_eula)
3. فایل یا متن WireGuard را وارد کنید. در «مسیریابی برنامه‌ها» فایل اجرایی یا پوشه را اضافه کنید. برای بازی‌هایی که لانچر یا چند فایل اجرایی مختلف دارند، می‌توانید پوشهٔ بازی و فایل اجرایی لانچر را به‌عنوان موارد جداگانه اضافه کنید.
4. روی «وصل شو» بزنید. تغییر قواعد مسیریابی در اتصال بعدی اعمال می‌شود. در صورت باقی‌ماندن قفل شبکه، «بازگردانی اینترنت» فرمان بازنشانی WireSock را اجرا می‌کند.

در «تنظیمات ← داده‌ها و تنظیمات برنامه» می‌توانید مسیر واقعی پوشهٔ `%LOCALAPPDATA%\RouteDesk` را ببینید و باز کنید. فایل `settings.json` پروفایل‌ها، مسیرها، گزینه‌های برنامه و مصرف ثبت‌شده را نگه می‌دارد. `settings.json.bak` پشتیبان پیشین و `logs` محل گزارش‌های فعالیت است. متن پیکربندی با DPAPI به همان حساب ویندوز وابسته است. خروجی دستی `.conf` برای انتقال شامل کلید به‌شکل متن ساده است. WireSock پروفایل‌های واردشده به سرویس را در فضای خودش ذخیره می‌کند.

از «تنظیمات ← به‌روزرسانی برنامه» می‌توانید آخرین نسخهٔ پایدار GitHub را با اینترنت مستقیم یا از طریق یک پروفایل WireGuard بررسی و نصب کنید. RouteDesk مسیر انتخاب‌شده را برای بررسی و دانلود به کار می‌گیرد و فایل را با SHA-256 تطبیق می‌دهد. هنگام تغییر موقت مسیر، اتصال فعلی WireSock پس از بررسی یا دانلود دوباره برقرار می‌شود. برای دانلود دستی، «نسخه‌های GitHub» را انتخاب کنید.

کمینه‌کردن پنجره برنامه را در سینی نگه می‌دارد. اتصال WireSock مستقل از پنجره است و بستن RouteDesk آن را قطع نمی‌کند. برای اتصال خودکار پس از باز کردن برنامه، گزینهٔ مربوط را در تنظیمات فعال کنید.

نسخهٔ رایگان WireSock برای استفادهٔ شخصی، آموزشی و غیرانتفاعی است. ارسال گزارش خرابی به Sentry در WireSock به‌طور پیش‌فرض فعال است و از داخل WireSock می‌توانید آن را خاموش کنید. [شرایط و حریم خصوصی WireSock](https://wiresock.net/license/wiresock_eula)

رابط اتصال، پیام‌های خطا و آیکون سینی RouteDesk همگی در خود برنامه‌اند. RouteDesk رابط گرافیکی WireSock را باز نمی‌کند و فرمان‌های سرویس را در پس‌زمینه اجرا می‌کند. نصب رسمی همچنان در ویندوز ثبت می‌شود. اگر قبلاً اجرای رابط جداگانهٔ WireSock هنگام ورود را فعال کرده‌اید، گزینهٔ `Start app on sign-in` را در تنظیمات همان برنامه خاموش کنید و `Exit app` را از منوی سینی آن بزنید. [تنظیمات اجرای خودکار](https://wiresock.net/documentation/wiresock-secure-connect/general-settings.html) · [خروج از رابط مستقل](https://wiresock.net/documentation/wiresock-secure-connect/connect.html)

## ساخت نسخه

GitHub پس از هر پوش روی شاخهٔ `main` آزمون‌ها را اجرا می‌کند و نصب‌کننده و فایل‌های مستقل ویندوز برای x64، ARM64 و x86 را در **Artifacts** قرار می‌دهد. پوش یک تگ هم‌نام با نسخهٔ پروژه، مانند `v0.3.0`، همان فایل‌ها را در **Releases** منتشر می‌کند. پوشهٔ محلی `product` با Git دنبال نمی‌شود. [ساخت‌های GitHub Actions](https://github.com/hosseinpv1379/RouteDesk/actions/workflows/build-windows.yml) · [نسخه‌های منتشرشده](https://github.com/hosseinpv1379/RouteDesk/releases)

برای ساخت نصب‌کننده در ویندوز با SDK تعیین‌شده در [global.json](global.json)، PowerShell 7.4 و Inno Setup 6.3 یا بالاتر، از ریشهٔ پروژه اجرا کنید.

```powershell
dotnet run --project Tests/Tests.csproj -c Release
pwsh -NoProfile -File ./Build-Product.ps1 -Installer
```

این دستور `RouteDesk-Setup.exe`، فایل‌های مستقل و `SHA256SUMS.txt` را در `product` می‌سازد. برای ساخت فایل مستقل یک معماری از `-Runtime win-x64` استفاده کنید. اگر کامپایلر Inno Setup در مسیر دیگری است، مسیر `ISCC.exe` را با `-InnoSetupCompiler` بدهید. اجرای RouteDesk به نصب جداگانهٔ .NET Desktop Runtime نیاز ندارد. نصب خودکار WireSock از بسته‌های رسمی محلی استفاده می‌کند. [راهنمای نصب آفلاین WireSock](https://wiresock.net/documentation/wiresock-secure-connect/how-to-setup.html#offline-installer)

برای نسخهٔ امضاشده، سه فایل اجرایی را امضا کنید، ابزار امضای `RouteDeskSign` را در Inno Setup پیکربندی کنید و `installer/RouteDesk.iss` را با گزینهٔ `/DUseSigning` کامپایل کنید. حذف RouteDesk از **Installed apps**، پروفایل‌های کاربر و نصب WireSock را حفظ می‌کند.

[آزمون‌های مستقل فاز صفر](Phase0/README.md) برای بررسی نصب روی ویندوز و مسیر واقعی ترافیک در دسترس‌اند.

## مجوز

کد و مستندات RouteDesk تحت [مجوز MIT](LICENSE) منتشر می‌شوند. مجوز و اطلاعیه‌های کتابخانه‌های همراه در [ThirdPartyNotices](ThirdPartyNotices) آمده‌اند. WireSock Secure Connect جداگانه با مجوز ناشر نصب می‌شود. [مجوز WireSock](https://wiresock.net/license/wiresock_eula)

## Quick start

1. Download `RouteDesk-Setup.exe` from [Releases](https://github.com/hosseinpv1379/RouteDesk/releases/latest), run it, and choose the installation folder. Setup selects the right build for your Windows architecture.
2. If WireSock is missing, put the official WireSock Secure Connect 3.8.2.1 installer beside RouteDesk. If Windows lacks .NET Desktop Runtime 10, place the 10.0.15 offline installer there as well. RouteDesk verifies both installers and asks before running them. [WireSock installer](https://wiresock.net/wiresock-secure-connect/download) · [.NET Desktop Runtime](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)
3. Import your WireGuard configuration, select the apps or folders to route, and connect. You can switch to English in Settings.

RouteDesk source is [MIT licensed](LICENSE). WireSock is a separate component governed by its [publisher’s EULA](https://wiresock.net/license/wiresock_eula).
