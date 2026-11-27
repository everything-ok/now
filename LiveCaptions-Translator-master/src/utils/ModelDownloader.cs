using System.IO;
using System.Net.Http;
using System.Windows;

namespace LiveCaptionsTranslator.utils
{
    /// <summary>
    /// Downloads the sherpa-onnx streaming ASR model if it is not present.
    /// Tries several mirrors so it also works behind regional network restrictions.
    /// </summary>
    public static class ModelDownloader
    {
        private static readonly (string Remote, string Local)[] FILES =
        [
            ("tokens.txt", "tokens.txt"),
            ("encoder-epoch-99-avg-1.int8.onnx", "encoder-epoch-99-avg-1.int8.onnx"),
            ("decoder-epoch-99-avg-1.int8.onnx", "decoder-epoch-99-avg-1.int8.onnx"),
            ("joiner-epoch-99-avg-1.int8.onnx", "joiner-epoch-99-avg-1.int8.onnx"),
        ];

        private static readonly string[] REPOS =
        [
            "https://hf-mirror.com/csukuangfj/sherpa-onnx-streaming-zipformer-bilingual-zh-en-2023-02-20/resolve/main",
            "https://huggingface.co/csukuangfj/sherpa-onnx-streaming-zipformer-bilingual-zh-en-2023-02-20/resolve/main",
        ];

        private static readonly HttpClient http = new()
        {
            Timeout = TimeSpan.FromMinutes(30),
        };

        public static bool EnsureModel(string dir)
        {
            if (LocalAsrEngine.IsModelReady(dir))
                return true;

            return DownloadModel(dir).GetAwaiter().GetResult();
        }

        private static async Task<bool> DownloadModel(string dir)
        {
            Directory.CreateDirectory(dir);

            var progress = await Application.Current.Dispatcher.InvokeAsync(
                () => new ModelDownloadWindow());
            progress.Show();

            try
            {
                foreach (var (remote, local) in FILES)
                {
                    string targetPath = Path.Combine(dir, local);
                    if (File.Exists(targetPath))
                        continue;

                    Exception? lastError = null;
                    foreach (string repo in REPOS)
                    {
                        try
                        {
                            progress.Status = $"Downloading {local} ...";
                            await DownloadFile($"{repo}/{remote}", targetPath,
                                size => progress.SetProgress(local, size));
                            lastError = null;
                            break;
                        }
                        catch (Exception ex)
                        {
                            lastError = ex;
                        }
                    }

                    if (lastError != null)
                        throw new Exception($"Failed to download {local}: {lastError.Message}", lastError);
                }

                return true;
            }
            finally
            {
                progress.Close();
            }
        }

        private static async Task DownloadFile(string url, string targetPath,
            Action<(long Received, long? Total)> onProgress)
        {
            string tempPath = targetPath + ".download";
            try
            {
                using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
                response.EnsureSuccessStatusCode();

                long? total = response.Content.Headers.ContentLength;
                long received = 0;

                await using var source = await response.Content.ReadAsStreamAsync();
                await using var target = File.Create(tempPath);
                var chunk = new byte[81920];
                int read;
                while ((read = await source.ReadAsync(chunk)) > 0)
                {
                    await target.WriteAsync(chunk.AsMemory(0, read));
                    received += read;
                    onProgress((received, total));
                }
            }
            catch
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch
                {
                }
                throw;
            }
            File.Move(tempPath, targetPath);
        }
    }

    /// <summary>Minimal code-only progress window shown while the model downloads.</summary>
    public class ModelDownloadWindow : Window
    {
        private readonly System.Windows.Controls.ProgressBar progressBar = new()
        {
            Height = 18,
            Minimum = 0,
            Maximum = 100,
            Margin = new Thickness(0, 8, 0, 8),
        };
        private readonly System.Windows.Controls.TextBlock statusText = new()
        {
            Text = "Preparing...",
            TextWrapping = TextWrapping.Wrap,
        };

        public ModelDownloadWindow()
        {
            Title = "LiveCaptions Translator";
            Width = 420;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ResizeMode = ResizeMode.NoResize;

            Content = new System.Windows.Controls.StackPanel
            {
                Margin = new Thickness(16),
                Children =
                {
                    new System.Windows.Controls.TextBlock
                    {
                        Text = "Speech recognition model is required on this system. " +
                               "It is downloaded once and stored locally.",
                        TextWrapping = TextWrapping.Wrap,
                    },
                    progressBar,
                    statusText,
                },
            };
        }

        public string Status
        {
            set => Dispatcher.Invoke(() => statusText.Text = value);
        }

        public void SetProgress(string fileName, (long Received, long? Total) progress)
        {
            Dispatcher.Invoke(() =>
            {
                statusText.Text = progress.Total is long total
                    ? $"{fileName}  {progress.Received / 1048576.0:F1} / {total / 1048576.0:F1} MB"
                    : $"{fileName}  {progress.Received / 1048576.0:F1} MB";
                progressBar.Value = progress.Total is long t ? 100.0 * progress.Received / t : 0;
            });
        }
    }
}
