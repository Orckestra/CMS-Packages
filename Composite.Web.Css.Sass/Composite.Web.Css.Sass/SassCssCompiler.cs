using System;
using System.Diagnostics;
using System.IO;
using System.Web;
using Orckestra.Web.Css.CompileFoundation;

namespace Orckestra.Web.Css.Sass
{
    public class SassCssCompiler : ICssCompiler
    {
        private static object _lockerCompilation = new object();
        private const string  FileExtention = ".scss";
        public bool SupportsExtension(string extension)
        {
            return string.Compare(extension, FileExtention, StringComparison.InvariantCultureIgnoreCase) == 0;
        }

        /// <summary>
        ///
        /// </summary>
        /// <param name="sourceFilePath">virtual path to the Sass file</param>
        /// <returns>virtual path to the Css file</returns>
        public string CompileCss(string sourceFilePath)
        {
            var absoluteSassFilePath = HttpContext.Current.Server.MapPath(sourceFilePath);
            var filePathCss = absoluteSassFilePath.Substring(0, absoluteSassFilePath.Length - FileExtention.Length) + ".min.css";

            CompileCss(absoluteSassFilePath, filePathCss);

            return sourceFilePath.Substring(0, sourceFilePath.Length - FileExtention.Length) + ".min.css";
        }

        public static void CompileCss(string sassFilePath, string cssFilePath, DateTime? folderLastUpdatedUtc = null)
        {
            lock(_lockerCompilation)
            {
                RunDartSass(sassFilePath, cssFilePath);

                if (folderLastUpdatedUtc.HasValue)
                {
                    File.SetLastWriteTimeUtc(cssFilePath, folderLastUpdatedUtc.Value);
                }
            }
        }

        /// <summary>
        /// Compiles a Sass file into a compressed CSS file with the Dart Sass runtime deployed in ~/Bin/DartSass.
        /// </summary>
        private static void RunDartSass(string sassFilePath, string cssFilePath)
        {
            var dartSassDirectory = Path.Combine(HttpRuntime.BinDirectory, "DartSass");

            var startInfo = new ProcessStartInfo
            {
                FileName = Path.Combine(dartSassDirectory, "dart.exe"),
                Arguments = $"\"{Path.Combine(dartSassDirectory, "sass.snapshot")}\" --style=compressed --no-source-map " +
                            $"--no-unicode --no-color --silence-deprecation=import \"{sassFilePath}\" \"{cssFilePath}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true
            };

            using (var process = Process.Start(startInfo))
            {
                string errors = process.StandardError.ReadToEnd();
                process.WaitForExit();

                if (process.ExitCode != 0)
                {
                    throw new CssCompileException($"Compiling sass failed. Exit code: {process.ExitCode}. {errors}");
                }
            }
        }
    }
}
