using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Web;
using Composite.Core;
using Orckestra.Web.Css.CompileFoundation;

namespace Orckestra.Web.Css.Sass
{
    public class SassCssCompiler : ICssCompiler
    {
        private static object _lockerCompilation = new object();
        private const string  FileExtention = ".scss";
        private const int CompilationTimeoutMs = 30000;
        private static readonly TimeSpan FailedCompilationRetryDelay = TimeSpan.FromMinutes(1);

        /// <summary>
        /// Maps a CSS file path to the time of its last failed compilation for the bundling package.
        /// </summary>
        private static readonly ConcurrentDictionary<string, DateTime> _failedCompilationsUtc =
            new ConcurrentDictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

        public bool SupportsExtension(string extension)
        {
            return string.Compare(extension, FileExtention, StringComparison.InvariantCultureIgnoreCase) == 0;
        }

        /// <summary>
        /// Compiles a Sass file for the bundling package. A failed compilation returns null, so that the bundle is not registered
        /// with outdated CSS: the page keeps its Sass link, and the compilation is tried again after one minute.
        /// </summary>
        /// <param name="sourceFilePath">virtual path to the Sass file</param>
        /// <returns>virtual path to the Css file, or null if the compilation failed</returns>
        public string CompileCss(string sourceFilePath)
        {
            var absoluteSassFilePath = HttpContext.Current.Server.MapPath(sourceFilePath);
            var filePathCss = absoluteSassFilePath.Substring(0, absoluteSassFilePath.Length - FileExtention.Length) + ".min.css";

            if (_failedCompilationsUtc.TryGetValue(filePathCss, out DateTime failedUtc)
                && DateTime.UtcNow - failedUtc < FailedCompilationRetryDelay)
            {
                return null;
            }

            try
            {
                CompileCss(absoluteSassFilePath, filePathCss);
            }
            catch (Exception ex) when (ex is CssCompileException || ex is IOException)
            {
                _failedCompilationsUtc[filePathCss] = DateTime.UtcNow;
                Log.LogError(nameof(SassCssCompiler), ex);
                return null;
            }

            return sourceFilePath.Substring(0, sourceFilePath.Length - FileExtention.Length) + ".min.css";
        }

        /// <summary>
        /// Compiles a Sass file to a temporary file, then copies it over the CSS file.
        /// The temporary file name is unique, as several website instances may compile the same file at the same time.
        /// A failed compilation leaves the existing CSS file untouched.
        /// </summary>
        public static void CompileCss(string sassFilePath, string cssFilePath, DateTime? folderLastUpdatedUtc = null)
        {
            lock(_lockerCompilation)
            {
                var tempFilePath = $"{cssFilePath}.{Guid.NewGuid():N}.tmp";
                try
                {
                    RunDartSass(sassFilePath, tempFilePath);
                    File.Copy(tempFilePath, cssFilePath, overwrite: true);
                }
                finally
                {
                    File.Delete(tempFilePath);
                }

                if (folderLastUpdatedUtc.HasValue)
                {
                    File.SetLastWriteTimeUtc(cssFilePath, folderLastUpdatedUtc.Value);
                }
            }
        }

        /// <summary>
        /// Compiles a Sass file into a compressed CSS file with the Dart Sass runtime deployed in ~/Bin/DartSass.
        /// </summary>
        private static void RunDartSass(string sassFilePath, string outputFilePath)
        {
            var dartSassDirectory = Path.Combine(HttpRuntime.BinDirectory, "DartSass");

            var startInfo = new ProcessStartInfo
            {
                FileName = Path.Combine(dartSassDirectory, "dart.exe"),
                Arguments = $"\"{Path.Combine(dartSassDirectory, "sass.snapshot")}\" --style=compressed --no-source-map --no-error-css " +
                            $"--no-unicode --no-color --quiet \"{sassFilePath}\" \"{outputFilePath}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                StandardErrorEncoding = Encoding.UTF8
            };

            using (var process = Process.Start(startInfo))
            {
                var errors = process.StandardError.ReadToEndAsync();

                if (!process.WaitForExit(CompilationTimeoutMs))
                {
                    process.Kill();
                    process.WaitForExit();
                    throw new CssCompileException($"Compiling sass timed out after {CompilationTimeoutMs / 1000} seconds. File: {sassFilePath}");
                }

                if (process.ExitCode != 0)
                {
                    throw new CssCompileException($"Compiling sass failed. Exit code: {process.ExitCode}. {errors.Result}");
                }
            }
        }
    }
}
