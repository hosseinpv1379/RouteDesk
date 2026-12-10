# وضعیت تکمیل هدف RouteDesk

تاریخ بررسی: ۲۰۲۶-۱۲-۱۰

## معماری و محیط ساخت

- برنامه با C#/.NET 10 و رابط WPF ساخته می‌شود؛ `App` به `Core` و `WireSock` وابسته است. SDK در `global.json` روی `10.0.404` قفل شده است.
- SDK محلی در `tmp/RouteDesk-audit-20261210/dotnet` ناقص است. میزبان فقط runtime دات‌نت ۱۰ را دارد و SDK سراسری ندارد. build مستقیم Core و WireSock و harness رابط WPF و آزمون موفق‌اند؛ build استاندارد پروژه‌ها هنگام ارزیابی reference graph با `MSB4276` برای پوشه‌های SDK workload ناموجود متوقف می‌شود و خروجی عادی صفر خطا/هشدار نشان می‌دهد.
- آزمون قابل اجرا در harness موقت، سورس `Tests/Program.cs` را با اسمبلی‌های تازهٔ Core و WireSock می‌سازد و اجرا می‌کند. فایل‌های harness فقط زیر `tmp/` هستند و وارد مخزن نمی‌شوند.
- WireSock نصب‌شده دقیقاً نسخهٔ `3.8.2.1` است؛ `FileVersion` و `ProductVersion` هر دو این نسخه را تأیید کردند. executable پیدا‌شده `C:\Program Files\WireSock Secure Connect\command-line\wiresock-connect-cli.exe` است. اجرای بدون آرگومان، help همین نسخه را نشان داد و با کد خروجی ۱ تمام شد.
- help محلی فرمان‌های `list`, `connect`, `disconnect`, `status`, `import`, `export`, `delete`, `reset-network-lock` و گزینه‌های اتصال `-lac`, `-network-lock`, `-exit` را اعلام می‌کند. `-fallback-config` در خط syntax فرمان `connect` وجود ندارد؛ بنابراین RouteDesk در این نصب، انتخاب پشتیبان را نشان نمی‌دهد و گزینه را ارسال نمی‌کند. قابلیت پشتیبان فقط وقتی فعال می‌شود که help نصب‌شده آن را همراه مسیر فایل در syntax خود `connect` اعلام کند.
- WireGuard/VLESS اصلی تغییر نمی‌کند. تنظیمات و کانفیگ‌های ذخیره‌شده همچنان با DPAPI برای حساب جاری محافظت می‌شوند. تست‌ها کلید آزمایشی را در زمان اجرا می‌سازند؛ فایل `.conf` یا کلید واقعی در logs، tests یا git ثبت نشده است.
- تغییرهای پیش‌موجود کاربر در `Phase0/Xray-TUN-Assessment.md` و assertion مربوط به IPv6 در `Tests/Program.cs` حفظ و از commitها بیرون نگه داشته شدند.

## فازها

### فاز ۱ — پایهٔ قابل اعتماد

وضعیت: DONE — commit `a49e295`.

- آداپتور قابل جایگزینی و state machine اتصال با fake adapter اضافه شد. اتصال فقط پس از وضعیت `Connected` از CLI تأیید می‌شود.
- parser کانفیگ، سه حالت split tunnel، مسیر فولدر، نگهداری کانفیگ اصلی و حفاظت DPAPI پوشش دارند.

### فاز ۲ — تجربهٔ بازی و رابط

وضعیت: DONE — commit `d365426`.

- حداقل پنجره 960×640، design tokenهای مشترک، فارسی RTL و انگلیسی، تم روشن/تیره، حالت‌های خالی/خطا/نامشخص و ناوبری صفحات تکمیل شدند.
- کشف نصب‌های Steam، Epic و Riot از داده‌های محلی، علاقه‌مندی، پروفایل جدا برای بازی و اتصال/قطع خودکار اختیاری اضافه شد.
- آزمون سرورها، DNS و MTU از دادهٔ واقعی استفاده می‌کند. UI روشن می‌گوید ping به endpoint، ping بازی نیست و مقصد واردشده از داخل تونل سنجیده می‌شود.
- تاریخچهٔ نشست، ترافیک اندازه‌گیری‌شده و مقایسهٔ endpoint پیش/پس از اتصال ذخیره می‌شوند؛ مقدار اندازه‌گیری‌نشده «نامشخص» است.
- ۲۴ تصویر از شش صفحه برای دو زبان و دو تم در `docs/screens/` ثبت شدند. هشت تصویر Network و Settings پس از تغییرات فاز ۳ تازه‌سازی و بازبینی شدند.

### فاز ۳ — کیفیت و انتشار

وضعیت: DONE — پیاده‌سازی، بررسی، گزارش و commit فاز ثبت شدند.

- reconnect خودکار با backoff، شروع با ویندوز و میان‌بر `Ctrl+Alt+G` موجود است.
- RouteDesk help همان executable نصب‌شده را در شروع می‌خواند. کنترل و فرمان network lock فقط وقتی هم `-network-lock` و هم `reset-network-lock` تأیید شوند فعال‌اند؛ `-lac` و fallback نیز جداگانه از syntax خط `connect` بررسی می‌شوند. برای preference ذخیره‌شدهٔ ناسازگار، پیام و اقدام پاک‌کردن تنظیم وجود دارد.
- تحلیل شبکه DNS، MTU، resolution/ping endpoint و probe مقصد از داخل تونل را دارد. گزارش خروجی فقط وضعیت و اندازه‌گیری‌ها/شمارش‌ها را دارد و نام پروفایل، hostname، IP، مسیر و کانفیگ را حذف می‌کند.
- انتخاب پروفایل پشتیبان و ارسال `-fallback-config <path>` فقط برای CLI سازگاری که help خودش این syntax را اعلام کند پیاده‌سازی شده؛ نسخهٔ نصب‌شدهٔ ۳٫۸٫۲٫۱ چنین گزینه‌ای را اعلام نمی‌کند.
- اسکریپت Inno Setup نصب‌کننده و حذف‌کننده را تعریف می‌کند؛ آزمون بسته‌بندی نهایی به Inno Setup، payload معتبر و VM تمیز وابسته است.

## پذیرش نهایی

| کد | وضعیت | شاهد یا مانع |
| --- | --- | --- |
| A1 | BLOCKED | Core، WireSock، harness WPF و harness آزمون جداگانه با صفر هشدار/خطا build شدند. `dotnet build RouteDesk.slnx`, `dotnet build App/App.csproj` و `Build-Product.ps1` با SDK ناقص در graph/restore متوقف شدند؛ build استاندارد صفر diagnostic می‌دهد. |
| A2 | DONE | suite تازه: ۱۰۰ PASS و ۰ FAIL. |
| A3 | DONE | تست‌ها ورودی خراب، کلید، آدرس، endpoint و section نامعتبر را رد می‌کنند. |
| A4 | DONE | سه حالت split، ورودی خالی/غیرمجاز، مسیر فولدر و حفظ کانفیگ اصلی پوشش دارند. |
| A5 | DONE | state machine و fake adapter گذارها، خطا و رد تأیید صرف فرمان connect را پوشش می‌دهند. |
| A6 | DONE | ۲۴ screenshot در `docs/screens/`؛ دو زبان، دو تم، شش صفحه، بازبینی بصری انجام شد. |
| A7 | BLOCKED | WireSock پین‌شده نصب است، اما کانفیگ/سرور آزمایشی کنترل‌شده نداریم؛ handshake واقعی اجرا نشد. |
| A8 | BLOCKED | نیازمند دو برنامهٔ آزمایشی، کانفیگ واقعی و مقایسهٔ IP خروجی داخل/خارج تونل است. |
| A9 | BLOCKED | نیازمند تونل واقعی، آزمون بستن اجباری برنامه و بررسی بازیابی network lock روی Windows آزمایشی است. |
| A10 | DONE | تست خودکار مقدار محرمانهٔ موقت را به formatter امن می‌دهد؛ مقدار خام در رویداد ثبت‌شده نیست. CLI و گزارش خروجی هم متن خام کانفیگ را لاگ/صادر نمی‌کنند. |
| A11 | BLOCKED | `ISCC.exe` نصب نیست و VM تمیز Windows در دسترس نیست؛ نصب/حذف end-to-end انجام نشد. |

## مراحل دستی برای معیارهای مسدود

- **A1:** SDK کامل .NET 10.0.404 را روی Windows آماده کنید؛ `dotnet build RouteDesk.slnx -c Release` و `dotnet build Tests/Tests.csproj -c Release` را اجرا و خروجی را ثبت کنید. SDK فعلی پوشه‌های `Microsoft.NET.SDK.WorkloadAutoImportPropsLocator` و `Microsoft.NET.SDK.WorkloadManifestTargetsLocator` را ندارد.
- **A7:** روی Windows x64 آزمایشی با WireSock 3.8.2.1، کانفیگ و سرور تستی را فقط محلی استفاده کنید؛ از RouteDesk وصل شوید، handshake/ترافیک و وضعیت CLI را تأیید کنید، Disconnect بزنید و آفلاین‌شدن را بررسی کنید.
- **A8:** دو برنامهٔ تستی را آماده کنید، فقط یکی را در پروفایل منتخب بگذارید و egress IP هر دو را جدا ثبت کنید؛ یکی باید از تونل و دیگری مستقیم خارج شود.
- **A9:** روی محیط آزمایشی به پروفایل با network lock وصل شوید؛ Disconnect عادی، سپس بستن اجباری RouteDesk را جداگانه آزمایش کنید. اینترنت را بررسی و در صورت باقی‌ماندن lock، `Restore internet` را اجرا کنید. در help نسخهٔ فعلی، `reset-network-lock` برای بازیابی اعلام شده است.
- **A11:** Inno Setup 6.3+، payloadهای معتبر WireSock/.NET و VM تمیز Windows را آماده کنید؛ installer را بسازید، نصب/اجرا را بررسی کنید، uninstall انجام دهید و نبود سرویس، آداپتور و فایل‌های برنامه را تأیید کنید.
- **Fallback:** help همین نسخهٔ ۳٫۸٫۲٫۱ fallback را برای `wiresock-connect-cli.exe connect` اعلام نمی‌کند و این گزینه در UI غیرفعال می‌ماند. اگر help نسخهٔ بعدی `-fallback-config <path>` را در syntax `connect` اعلام کرد، دو کانفیگ کنترل‌شده را انتخاب و failover واقعی را روی Windows آزمایشی بررسی کنید.
