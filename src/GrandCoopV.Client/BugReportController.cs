#if GRANDCOOP_DEVTOOLS
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using GTA;
using GTA.Native;
using GTA.UI;
using RageCoop.Client.Scripting;

namespace GrandCoopV.Client
{
    // Dev-only user-initiated bug report box + GTA V window JPEG snapshot uploader.
    // Player presses F10 (or clicks F7 -> Send Bug Report), types a message, hits Enter,
    // and sends their message + game screenshot to the server's debug-snapshots folder.
    internal sealed class BugReportController
    {
        private enum State { Idle, WaitingBeforeCapture, Typing }

        [StructLayout(LayoutKind.Sequential)]
        private struct SnapRect { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct SnapPoint { public int X, Y; }

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr FindWindow(string lpClassName, string lpWindowName);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern bool GetClientRect(IntPtr hWnd, out SnapRect lpRect);

        [DllImport("user32.dll")]
        private static extern bool ClientToScreen(IntPtr hWnd, ref SnapPoint lpPoint);

        private State _state = State.Idle;
        private int _preCaptureFramesRemaining = 0;
        private Func<string, string> _pendingStateBuilder = null;
        private Bitmap _capturedBitmap = null;
        private string _capturedTag = string.Empty;
        private string _capturedStateText = string.Empty;

        public bool IsOpen => _state != State.Idle;

        public void OpenPrompt(Func<string, string> buildStateDump, bool waitForMenuClear = false)
        {
            if (_state != State.Idle) return;
            try
            {
                RageCoopBridge.SetTypingHotkeySuppression(true);
                if (waitForMenuClear)
                {
                    _pendingStateBuilder = buildStateDump;
                    _preCaptureFramesRemaining = 2;
                    _state = State.WaitingBeforeCapture;
                    return;
                }
                CaptureNowAndOpenKeyboard(buildStateDump);
            }
            catch (Exception ex)
            {
                Cleanup();
                CoopLog.WarnThrottled("BugReportController.OpenPrompt", ex);
            }
        }

        private void CaptureNowAndOpenKeyboard(Func<string, string> buildStateDump)
        {
            DisposeCapturedBitmap();
            _capturedTag = "report_" + DateTime.UtcNow.ToString("yyyyMMdd_HHmmss", System.Globalization.CultureInfo.InvariantCulture);
            _capturedBitmap = CaptureGtaWindowBitmap(out string captureNote);
            string baseDump = buildStateDump != null ? (buildStateDump(_capturedTag) ?? string.Empty) : string.Empty;
            _capturedStateText = baseDump + captureNote;

            GTA.UI.Screen.ShowSubtitle("~b~Bug Report:~w~ Screenshot captured! Type what went wrong, press ~g~ENTER~w~ to send (ESC to cancel).", 6000);
            Function.Call(Hash.DISPLAY_ONSCREEN_KEYBOARD, 1, "FMMC_MPM_NA", "", "", "", "", "", 180);
            _state = State.Typing;
        }

        public void Cleanup()
        {
            _state = State.Idle;
            _preCaptureFramesRemaining = 0;
            _pendingStateBuilder = null;
            _capturedTag = string.Empty;
            _capturedStateText = string.Empty;
            DisposeCapturedBitmap();
            RageCoopBridge.SetTypingHotkeySuppression(false);
        }

        public void Tick(Action<string, string, Bitmap, string> onSubmit)
        {
            if (_state == State.Idle) return;

            RageCoopBridge.SetTypingHotkeySuppression(true);
            Ped me = Game.Player.Character;
            if (me != null && me.Exists() && !me.IsInVehicle() && (me.IsGettingIntoVehicle || me.VehicleTryingToEnter != null))
            {
                me.Task.ClearAll();
            }

            if (_state == State.WaitingBeforeCapture)
            {
                _preCaptureFramesRemaining--;
                if (_preCaptureFramesRemaining > 0) return;
                Func<string, string> builder = _pendingStateBuilder;
                _pendingStateBuilder = null;
                try
                {
                    CaptureNowAndOpenKeyboard(builder);
                }
                catch (Exception ex)
                {
                    Cleanup();
                    CoopLog.WarnThrottled("BugReportController.DelayedCapture", ex);
                }
                return;
            }

            if (_state == State.Typing)
            {
                Function.Call(Hash.DISABLE_ALL_CONTROL_ACTIONS, 0);
                int status = Function.Call<int>(Hash.UPDATE_ONSCREEN_KEYBOARD);
                if (status == 0) return;

                if (status == 1)
                {
                    string raw = Function.Call<string>(Hash.GET_ONSCREEN_KEYBOARD_RESULT) ?? string.Empty;
                    string clean = SanitizeMessage(raw);
                    if (!string.IsNullOrEmpty(clean))
                    {
                        string tag = string.IsNullOrEmpty(_capturedTag)
                            ? ("report_" + DateTime.UtcNow.ToString("yyyyMMdd_HHmmss", System.Globalization.CultureInfo.InvariantCulture))
                            : _capturedTag;
                        Bitmap bmp = _capturedBitmap;
                        string stateText = _capturedStateText;
                        _capturedBitmap = null; // ownership transferred to upload callback
                        _capturedTag = string.Empty;
                        _capturedStateText = string.Empty;
                        _state = State.Idle;
                        RageCoopBridge.SetTypingHotkeySuppression(false);
                        try
                        {
                            onSubmit?.Invoke(tag, clean, bmp, stateText);
                        }
                        catch (Exception ex)
                        {
                            if (bmp != null)
                            {
                                try { bmp.Dispose(); } catch (Exception dEx) { CoopLog.WarnThrottled("BugReportController.DisposeOnSubmitError", dEx); }
                            }
                            CoopLog.WarnThrottled("BugReportController.Submit", ex);
                        }
                        return;
                    }
                }
                Cleanup();
                Notification.PostTicker("~y~Bug Report:~w~ Cancelled.", false);
            }
        }

        private void DisposeCapturedBitmap()
        {
            if (_capturedBitmap != null)
            {
                try { _capturedBitmap.Dispose(); } catch (Exception dEx) { CoopLog.WarnThrottled("BugReportController.DisposeCaptured", dEx); }
                _capturedBitmap = null;
            }
        }

        public static string SanitizeMessage(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            var sb = new StringBuilder(raw.Length);
            for (int i = 0; i < raw.Length && sb.Length < 180; i++)
            {
                char c = raw[i];
                if (c == '\r' || c == '\n' || c == '\t') sb.Append(' ');
                else if (c >= 32 && c < 127) sb.Append(c);
            }
            return sb.ToString().Trim();
        }

        public static void CaptureAndUploadWindow(string tag, string stateText, int evtSnapshotChunk, Func<bool> isActive)
        {
            Bitmap captured = CaptureGtaWindowBitmap(out string captureNote);
            UploadPreCapturedWindow(captured, tag, stateText + captureNote, evtSnapshotChunk, isActive);
        }

        public static void UploadPreCapturedWindow(Bitmap captured, string tag, string stateText, int evtSnapshotChunk, Func<bool> isActive)
        {
            ThreadPool.QueueUserWorkItem(_ => UploadEncodedSnapshot(captured, tag, stateText, evtSnapshotChunk, isActive));
        }

        private static Bitmap CaptureGtaWindowBitmap(out string captureNote)
        {
            captureNote = string.Empty;
            Bitmap captured = null;
            try
            {
                IntPtr hwnd = FindWindow("grcWindow", null);
                IntPtr fg = GetForegroundWindow();
                if (hwnd != IntPtr.Zero && hwnd == fg)
                {
                    SnapRect rc;
                    SnapPoint pt = new SnapPoint { X = 0, Y = 0 };
                    if (GetClientRect(hwnd, out rc) && ClientToScreen(hwnd, ref pt))
                    {
                        int w = rc.Right - rc.Left;
                        int h = rc.Bottom - rc.Top;
                        if (w >= 320 && h >= 200 && w <= 7680 && h <= 4320)
                        {
                            captured = new Bitmap(w, h, PixelFormat.Format24bppRgb);
                            using (Graphics g = Graphics.FromImage(captured))
                            {
                                g.CopyFromScreen(pt.X, pt.Y, 0, 0, new Size(w, h), CopyPixelOperation.SourceCopy);
                            }
                        }
                    }
                }
                else
                {
                    captureNote = "note=gtav_window_not_focused\n";
                }
            }
            catch (Exception ex)
            {
                captureNote = "note=capture_err_" + ex.GetType().Name + "\n";
                if (captured != null)
                {
                    try { captured.Dispose(); } catch (Exception dEx) { CoopLog.WarnThrottled("BugReportController.DisposeOnError", dEx); }
                    captured = null;
                }
            }
            return captured;
        }

        private static void UploadEncodedSnapshot(Bitmap captured, string tag, string stateText, int evtSnapshotChunk, Func<bool> isActive)
        {
            try
            {
                if (captured == null)
                {
                    API.SendCustomEvent(evtSnapshotChunk, tag, 0, 0, "", stateText, false);
                    return;
                }

                byte[] jpegBytes = EncodeScaledJpeg(captured);
                if (jpegBytes == null || jpegBytes.Length == 0)
                {
                    API.SendCustomEvent(evtSnapshotChunk, tag, 0, 0, "", stateText, false);
                    return;
                }

                string b64 = Convert.ToBase64String(jpegBytes);
                const int chunkChars = 8000;
                int totalChunks = (b64.Length + chunkChars - 1) / chunkChars;
                for (int idx = 0; idx < totalChunks; idx++)
                {
                    if (!isActive() || !API.IsOnServer) break;
                    int off = idx * chunkChars;
                    int len = Math.Min(chunkChars, b64.Length - off);
                    API.SendCustomEvent(evtSnapshotChunk, tag, idx, totalChunks, b64.Substring(off, len), idx == 0 ? stateText : "", true);
                    if (totalChunks > 1) Thread.Sleep(85);
                }
            }
            catch (Exception ex)
            {
                API.Logger?.Warning("[GrandCoopV] Snapshot upload failed: " + ex.Message);
            }
        }

        private static byte[] EncodeScaledJpeg(Bitmap captured)
        {
            try
            {
                const int maxW = 800;
                int tw = captured.Width > maxW ? maxW : captured.Width;
                int th = Math.Max(180, (int)Math.Round(captured.Height * ((double)tw / captured.Width)));
                using (Bitmap scaled = new Bitmap(tw, th, PixelFormat.Format24bppRgb))
                {
                    using (Graphics g = Graphics.FromImage(scaled))
                    {
                        g.InterpolationMode = InterpolationMode.Bilinear;
                        g.DrawImage(captured, 0, 0, tw, th);
                    }
                    using (MemoryStream ms = new MemoryStream())
                    {
                        ImageCodecInfo enc = GetJpegEncoder();
                        if (enc != null)
                        {
                            using (EncoderParameters ep = new EncoderParameters(1))
                            {
                                ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 62L);
                                scaled.Save(ms, enc, ep);
                            }
                        }
                        else
                        {
                            scaled.Save(ms, ImageFormat.Jpeg);
                        }
                        return ms.ToArray();
                    }
                }
            }
            finally
            {
                try { captured.Dispose(); } catch (Exception dEx) { CoopLog.WarnThrottled("BugReportController.DisposeFinally", dEx); }
            }
        }

        private static ImageCodecInfo GetJpegEncoder()
        {
            ImageCodecInfo[] codecs = ImageCodecInfo.GetImageEncoders();
            for (int i = 0; i < codecs.Length; i++)
            {
                if (codecs[i].FormatID == ImageFormat.Jpeg.Guid) return codecs[i];
            }
            return null;
        }
    }
}
#endif
