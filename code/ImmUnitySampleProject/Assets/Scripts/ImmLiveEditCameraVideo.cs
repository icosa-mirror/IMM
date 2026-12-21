#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace ImmPlayer
{
    // Encode finished frames, never the headset display. The render folder remains useful
    // after an encoder failure or cancellation.
    internal sealed class ImmLiveEditCameraVideo : IDisposable
    {
        private readonly Process process;
        private readonly string temporary, destination;
        private volatile string error;

        internal static string FindEncoder()
        {
            string configured = Environment.GetEnvironmentVariable("IMM_FFMPEG");
            if (!string.IsNullOrEmpty(configured) && Path.IsPathRooted(configured) && File.Exists(configured))
                return configured;
            foreach (var entry in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            {
                string directory = entry.Trim().Trim('"');
                if (string.IsNullOrEmpty(directory) || !Path.IsPathRooted(directory)) continue;
                string path = Path.Combine(directory, "ffmpeg.exe");
                if (File.Exists(path)) return path;
            }
            return null;
        }

        internal ImmLiveEditCameraVideo(string executable, string folder, int rate, int width, int height,
            double duration, bool sound)
        {
            temporary = Path.Combine(folder, "encoding.mp4");
            destination = Path.Combine(folder, "video.mp4");
            // Use the first shot's framing for the output canvas. A portrait cut inside
            // a landscape sequence should have side bars, never a stretched image.
            width += width & 1;
            height += height & 1;
            string size = $"{width}:{height}";
            string filter = $"scale={size}:force_original_aspect_ratio=decrease,pad={size}:(ow-iw)/2:(oh-ih)/2,setsar=1";
            string audio = sound ? "-i audio.wav -map 0:v:0 -map 1:a:0 -c:a aac -b:a 192k" : "-an";
            string seconds = duration.ToString("0.#########", CultureInfo.InvariantCulture);
            process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = executable,
                    WorkingDirectory = folder,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true,
                    Arguments = $"-hide_banner -nostdin -loglevel error -n -framerate {rate} -start_number 0 " +
                        $"-i frame-%06d.png {audio} -vf {filter} -c:v libx264 -pix_fmt yuv420p " +
                        $"-crf 18 -preset veryfast -t {seconds} -movflags +faststart encoding.mp4"
                }
            };
            process.ErrorDataReceived += (_, args) =>
            {
                if (!string.IsNullOrWhiteSpace(args.Data) && error == null) error = args.Data;
            };
            try
            {
                if (!process.Start()) throw new IOException("Could not start FFmpeg.");
                process.BeginErrorReadLine();
            }
            catch { Dispose(); throw; }
        }

        internal bool Completed()
        {
            if (!process.HasExited) return false;
            process.WaitForExit(); // Drain the last diagnostic after the encoder exits.
            if (process.ExitCode != 0)
                throw new IOException($"FFmpeg failed ({process.ExitCode}). {error} Frames retained.");
            File.Move(temporary, destination);
            return true;
        }

        public void Dispose()
        {
            try
            {
                if (!process.HasExited) process.Kill();
            }
            catch (InvalidOperationException) { } // Never started, or exited during cancellation.
            finally { process.Dispose(); }
        }
    }
}
#endif
