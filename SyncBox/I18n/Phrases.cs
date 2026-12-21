using System;
using System.Collections.Generic;

namespace SyncBox.I18n
{
    /// <summary>
    /// Sentences the view model builds at run time (status line, audio status, network
    /// hints). Keys are the English text, so a call site does not need an id and a
    /// sentence without a translation simply stays English.
    /// </summary>
    internal static class Phrases
    {
        private static readonly Dictionary<string, string> Persian = new(StringComparer.Ordinal)
        {
            // Connection state shown next to the FPS counter and in the sidebar.
            ["Connected"] = "متصل",
            ["Disconnected"] = "قطع",
            ["Streaming"] = "در حال پخش",
            ["Stopping"] = "در حال توقف",
            ["Stopped"] = "متوقف",
            ["Faulted"] = "خطا",
            ["Error"] = "خطا",
            ["No controller"] = "کنترلری پیدا نشد",
            ["Connect failed"] = "اتصال ناموفق",
            ["Searching on Wi-Fi..."] = "جست‌وجو در وای‌فای...",

            // Hints that sit under the device lists until something is scanned.
            ["Scan to list the Wi-Fi networks in range."] = "برای فهرست شبکه‌های وای‌فای در دسترس، «جست‌وجو» را بزنید.",
            ["Scan to list the devices connected to your router."] = "برای فهرست دستگاه‌های متصل به روتر، «جست‌وجو» را بزنید.",
            ["Looking for devices on your network..."] = "جست‌وجوی دستگاه‌های شبکه شما...",
            ["Scanning the Wi-Fi networks in range..."] = "جست‌وجوی شبکه‌های وای‌فای در دسترس...",
            ["Searching for the SyncBox Wi-Fi network..."] = "جست‌وجوی شبکه وای‌فای SyncBox...",

            // Short status lines shown in the title bar.
            ["Looking for the controller on USB..."] = "جست‌وجوی کنترلر روی USB...",
            ["Test pattern sent."] = "الگوی آزمایشی ارسال شد.",
            ["The controller stopped answering, so ACK waiting was turned off."] =
                "کنترلر پاسخ نداد، بنابراین انتظار برای تأییدیه خاموش شد.",
            ["GPU capture is unavailable; using CPU capture instead."] =
                "ضبط GPU در دسترس نیست؛ از ضبط CPU استفاده می‌شود.",
            ["Screen capture stopped and could not be restarted. Choose CPU capture in Settings."] =
                "ضبط صفحه متوقف شد و دوباره راه نیفتاد. در تنظیمات ضبط CPU را انتخاب کنید.",
            ["Screen capture failed: "] = "ضبط صفحه با خطا روبه‌رو شد: ",
            ["The screen changed."] = "صفحه تغییر کرد.",
            ["Layout: "] = "چیدمان: ",

            // Connecting: the address is found, never typed.
            ["No Sync Box answered. Check that the controller is powered on and on the same router, then press CONNECT again."] =
                "هیچ Sync Boxی پاسخ نداد. مطمئن شوید کنترلر روشن است و روی همان روتر قرار دارد، سپس دوباره «اتصال» را بزنید.",

            // Screen capture. The GPU path can be blinded by a fullscreen game, and the
            // stream then drops to GDI capture for the rest of the run.
            ["A fullscreen game hid the desktop from GPU capture, so this stream switched to CPU capture. Start and stop streaming to go back to the GPU."] =
                "یک بازی تمام‌صفحه دسکتاپ را از دید ضبط GPU پنهان کرد، بنابراین این پخش به ضبط CPU سوییچ شد. برای بازگشت به GPU پخش را متوقف و دوباره شروع کنید.",
            ["Desktop duplication stopped delivering frames and could not be rebuilt. Switch to CPU capture if this keeps happening."] =
                "ضبط دسکتاپ دیگر فریمی نمی‌دهد و بازسازی نشد. اگر تکرار شد، در تنظیمات ضبط CPU را انتخاب کنید.",
            ["The desktop changed (fullscreen game, resolution or display mode)."] =
                "دسکتاپ تغییر کرد (بازی تمام‌صفحه، تغییر رزولوشن یا حالت نمایش).",
            ["CPU capture is unavailable: "] = "ضبط CPU در دسترس نیست: ",

            // Audio status line.
            ["Ready — press Live preview to test audio, or START to stream to LEDs."] =
                "آماده — برای آزمایش صدا «پیش‌نمایش زنده» یا برای ارسال به LEDها START را بزنید.",
            ["Audio preview stopped."] = "پیش‌نمایش صدا متوقف شد.",
            ["Opening Windows audio endpoint..."] = "باز کردن خروجی صوتی ویندوز...",

            // Settings and tuning.
            ["Settings saved."] = "تنظیمات ذخیره شد.",
            ["Settings could not be saved."] = "تنظیمات ذخیره نشد.",
            ["Sync controls applied and saved."] = "کنترل‌های همگام‌سازی اعمال و ذخیره شد.",
            ["Sync controls reset to defaults."] = "کنترل‌های همگام‌سازی به پیش‌فرض برگشت.",
            ["Equalizer reset to flat response."] = "اکولایزر به پاسخ تخت برگشت.",
            ["Tuning reset to defaults."] = "تنظیمات به پیش‌فرض برگشت.",

            // Transport line under the USB / Wi-Fi switch.
            ["USB serial · fixed 2,000,000 baud"] = "USB سریال · نرخ ثابت ۲٬۰۰۰٬۰۰۰ باد",
            ["Wi-Fi / Telnet (TCP 23) · no baud rate — frames go at network speed"] =
                "وای‌فای / Telnet (پورت TCP 23) · بدون نرخ باد — فریم‌ها با سرعت شبکه می‌روند",

            // LED test button.
            ["Connect to the controller first - USB Detect or the Wi-Fi find - then press Test LEDs."] =
                "اول به کنترلر وصل شوید - با «تشخیص» روی USB یا جست‌وجوی وای‌فای - بعد «آزمایش LEDها» را بزنید.",
            ["The strip is already showing the capture. Stop syncing, then press Test LEDs."] =
                "نوار همین حالا تصویر ضبط‌شده را نشان می‌دهد. همگام‌سازی را متوقف کنید و بعد «آزمایش LEDها» را بزنید.",
            ["Connect a device before starting."] = "برای شروع، اول به یک دستگاه وصل شوید.",
            ["The controller stopped acknowledging frames, so ACK waiting was turned off. Expected the letter O after every frame."] =
                "کنترلر دیگر فریم‌ها را تأیید نمی‌کند، پس انتظار برای ACK خاموش شد. انتظار می‌رفت بعد از هر فریم حرف O بیاید.",

            // Messages that end with a detail appended by the caller.
            ["Automatic Wi-Fi connect failed: "] = "اتصال خودکار وای‌فای ناموفق بود: ",
            ["Capture stopped: "] = "ضبط متوقف شد: ",
            ["Could not enumerate windows: "] = "فهرست پنجره‌ها ممکن نشد: ",
            ["The network scan failed: "] = "جست‌وجوی شبکه ناموفق بود: ",
            ["The Wi-Fi scan failed: "] = "جست‌وجوی وای‌فای ناموفق بود: ",
            ["The Wi-Fi connection failed: "] = "اتصال وای‌فای ناموفق بود: ",
            ["Audio preview unavailable: "] = "پیش‌نمایش صدا در دسترس نیست: ",
            ["Language saved. Restart SyncBox to see the new language."] =
                "زبان ذخیره شد. برای دیدن زبان جدید، SyncBox را دوباره اجرا کنید.",
        };

        public static string Translate(string english, string language)
        {
            if (language != Translator.Persian || string.IsNullOrEmpty(english))
            {
                return english;
            }

            if (Persian.TryGetValue(english, out string exact))
            {
                return exact;
            }

            // Sentences that carry a detail after the colon ("Capture stopped: ..."),
            // so the translated part is still applied.
            foreach (KeyValuePair<string, string> pair in Persian)
            {
                if (pair.Key.EndsWith(": ", StringComparison.Ordinal) &&
                    english.StartsWith(pair.Key, StringComparison.Ordinal))
                {
                    return pair.Value + english[pair.Key.Length..];
                }
            }

            return english;
        }

        public static IReadOnlyDictionary<string, string> All => Persian;
    }
}
