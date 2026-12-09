using Newtonsoft.Json.Linq;
using NUglify;
using NUglify.JavaScript;
using Orckestra.Web.TypescriptESM.Interfaces;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web;
using System.Web.Hosting;
using static Orckestra.Web.TypescriptESM.Classes.Helper;

namespace Orckestra.Web.TypescriptESM.Classes.Services
{
    public class TypescriptCompileService : TypescriptService, ITypescriptCompileService
    {
        private string _taskName;
        private string _baseDirPath;
        private int _compilerTimeOutSeconds;
        private string _absolutePathConfigFile;
        private string _absolutePathDestFile;
        private string _absolutePathEntryFile;
        private string _absolutePathOutDir;
        private string _absolutePathRootDir;
        private bool _allowOverwrite;
        private bool _useMinification;
        private string _minifiedName;

        private readonly ReaderWriterLockSlim _lc = new ReaderWriterLockSlim();
        private bool _recompile = true;
        private static readonly char[] _invalidPathChars = Path.GetInvalidPathChars();

        public bool ConfigureService(
            string taskName,
            string baseDirPath,
            int compilerTimeOutSeconds,
            string pathConfigFile,
            string pathBundleFile,
            string pathEntryFile,
            bool allowOverwrite,
            bool useMinification,
            string minifiedName)
        {
            string warnMessage = ComposeExceptionInfo(nameof(ConfigureService), _taskName);

            _taskName = taskName;

            if (string.IsNullOrEmpty(baseDirPath))
            {
                RegisterException($"{warnMessage} Parameter \"{nameof(baseDirPath)}\" is null or empty. Cannot detect the site root directory.", 
                    typeof(ArgumentNullException));
                return false;
            }
            else if (!Directory.Exists(baseDirPath))
            {
                RegisterException($"{warnMessage} Directory \"{baseDirPath}\" does not exist.", typeof(DirectoryNotFoundException));
                return false;
            }
            _baseDirPath = baseDirPath;

            if (compilerTimeOutSeconds <= 0)
            {
                RegisterException($"{warnMessage} Parameter \"{nameof(compilerTimeOutSeconds)}\" cannot be zero or negative. " +
                    $"Current value: \"{compilerTimeOutSeconds}\".", typeof(ArgumentException));
                return false;
            }
            _compilerTimeOutSeconds = compilerTimeOutSeconds;

            if (string.IsNullOrEmpty(pathConfigFile))
            {
                RegisterException($"{warnMessage} Parameter \"{nameof(pathConfigFile)}\" is null or empty.", typeof(ArgumentNullException));
                return false;
            }

            _absolutePathConfigFile = HostingEnvironment.MapPath(pathConfigFile);
            if (string.IsNullOrEmpty(_absolutePathConfigFile))
            {
                RegisterException($"{warnMessage} Cannot get absolute path of the typescript config file \"tsconfig.json\" for the path " +
                    $"\"{pathConfigFile}\".", typeof(ArgumentNullException));
                return false;
            }
            else if (!File.Exists(_absolutePathConfigFile))
            {
                RegisterException($"{warnMessage} File {_absolutePathConfigFile} does not exist.", typeof(FileNotFoundException));
                return false;
            }

            if (!string.IsNullOrEmpty(pathEntryFile))
            {
                _absolutePathEntryFile = HostingEnvironment.MapPath(pathEntryFile);
                if (!File.Exists(_absolutePathEntryFile))
                {
                    RegisterException($"{warnMessage} Entry file \"{_absolutePathEntryFile}\" does not exist.", typeof(FileNotFoundException));
                    return false;
                }
            }
            else if (!ReadCompilerOptions(warnMessage))
            {
                return false;
            }

            if (string.IsNullOrEmpty(pathBundleFile))
            {
                RegisterException($"{warnMessage} Parameter \"{nameof(pathBundleFile)}\" is null or empty.", typeof(ArgumentNullException));
                return false;
            }

            _absolutePathDestFile = HostingEnvironment.MapPath(pathBundleFile);
            if (string.IsNullOrEmpty(_absolutePathDestFile))
            {
                RegisterException($"{warnMessage} Cannot get absolute path of the bundle file for the path \"{pathBundleFile}\".",
                    typeof(ArgumentNullException));
                return false;
            }

            _allowOverwrite = allowOverwrite;
            
            if (useMinification && string.IsNullOrEmpty(minifiedName))
            {
                RegisterException($"{warnMessage} To use minification, you have to set up \"{nameof(minifiedName)}\" parameter value.", 
                    typeof(ArgumentNullException));
                return false;
            }
            _useMinification = useMinification;
            _minifiedName = minifiedName;

            return true;
        }

        public bool InvokeService()
        {
            if (!IsSourceChanged())
            {
                return false;
            }
            else if (!_allowOverwrite && !string.IsNullOrEmpty(_absolutePathDestFile) && File.Exists(_absolutePathDestFile))
            {
                SetSourceLast();
                return false;
            }
            bool result = false;
            try
            {
                _lc.EnterWriteLock();
                if (!_recompile)
                {
                    return false;
                }
                result = ExecCompilation();
            }
            catch (Exception ex)
            {
                throw ex;
            }
            finally
            {
                _lc.ExitWriteLock();
            }
            return result;
        }

        private bool ExecCompilation()
        {
            _recompile = false;
            string warnMessage = ComposeExceptionInfo(nameof(InvokeService), _taskName);

            string compilerPath = Path.Combine(_baseDirPath, "Bin", "TypescriptESMCompiler", "tsc.exe");
            if (!File.Exists(compilerPath))
            {
                RegisterException($"{warnMessage} Cannot find the compiler executable on the path \"{compilerPath}\".", 
                    typeof(FileNotFoundException));
                return false;
            }

            Process tscProcess;
            
            try
            {
                tscProcess = Process.Start(new ProcessStartInfo()
                {
                    FileName = compilerPath,
                    Arguments = $"--project \"{_absolutePathConfigFile}\"",
                    RedirectStandardError = true,
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    WorkingDirectory = _baseDirPath,
                    CreateNoWindow = true
                });
            }
            catch (Exception ex)
            {
                RegisterException(ex);
                return false;
            }
            
            List<string> output = new List<string>();
            while (tscProcess.StandardOutput.Peek() > -1)
            {
                string line = tscProcess.StandardOutput.ReadLine();
                if (string.IsNullOrEmpty(line))
                {
                    continue;
                }
                output.Add(line);
            }
            while (tscProcess.StandardError.Peek() > -1)
            {
                string line = tscProcess.StandardError.ReadLine();
                if (string.IsNullOrEmpty(line))
                {
                    continue;
                }
                output.Add(line);
            }

            bool tscProcessResult = tscProcess.WaitForExit(_compilerTimeOutSeconds * 1000);
            if (!tscProcessResult)
            {
                if (!tscProcess.HasExited)
                {
                    try
                    {
                        tscProcess.Kill();
                    }
                    catch (Exception ex)
                    {
                        RegisterException(ex);
                        return false;
                    }
                }
                RegisterException($"{warnMessage} Typescript compilation timeout expired. Config file: \"{_absolutePathConfigFile}\".",
                    typeof(TimeoutException));
                return false;
            }

            if (tscProcess.ExitCode != 0)
            {
                if (!output.Any())
                {
                    RegisterException($"{warnMessage} Compilation ended with code {tscProcess.ExitCode}. " +
                        $"Config file: \"{_absolutePathConfigFile}\". No additional info.", typeof(Exception));
                    return false;
                }
                foreach (string el in output)
                {
                    Match match = Regex.Match(output[0], @"^(.+?\.ts)\(([0-9]+),([0-9]+)\)(.+)");
                    string tpFile = match?.Groups[1]?.Value;
                    
                    if (match.Success && !tpFile.Where(x=> _invalidPathChars.Contains(x)).Any())
                    {
                        string path = Path.Combine(_baseDirPath, match.Groups[1].Value.Replace("/", "\\"));
                        int line = int.Parse(match.Groups[2].Value);
                        HttpParseException hpe = new HttpParseException(string.Concat(
                            warnMessage,
                            "Message", match.Groups[4].Value, Environment.NewLine,
                            "Path: ", path, Environment.NewLine,
                            "Error line: ", line), null, path, null, line);

                        RegisterException(hpe);
                    }
                    else
                    {
                        RegisterException($"{warnMessage} Compilation ended with code {tscProcess.ExitCode}. " +
                            $"Config file: \"{_absolutePathConfigFile}\". Additional info: {string.Join(Environment.NewLine, output)}", 
                            typeof(Exception));
                        break;
                    }
                }
                return false;
            }
            bool bundled = _absolutePathEntryFile is null
                ? CreateBundle(compilerPath, warnMessage)
                : RunEsbuild(warnMessage);
            if (!bundled)
            {
                return false;
            }
            //kept minifying feature, but also BundlingAndMinification package could be used
            if (_useMinification)
            {
                try
                {
                    string minifiedFilePath = Path.Combine(
                        Path.GetDirectoryName(_absolutePathDestFile),
                        _minifiedName);

                    string bundleContent = File.ReadAllText(_absolutePathDestFile);
                    UglifyResult result = Uglify.Js(bundleContent, new CodeSettings { MinifyCode = true });
                    if (result.HasErrors)
                    {
                        throw new Exception(string.Join(Environment.NewLine, result.Errors));
                    }
                    File.WriteAllText(minifiedFilePath, result.Code);
                }
                catch (Exception ex)
                {
                    RegisterException(ex);
                    return false;
                }
            }
            return true;
        }

        /// <summary>
        /// Reads "outDir" and "rootDir" from the tsconfig file. Both are needed to locate the compiled file of a source file.
        /// </summary>
        private bool ReadCompilerOptions(string warnMessage)
        {
            try
            {
                JObject options = (JObject)JObject.Parse(File.ReadAllText(_absolutePathConfigFile))["compilerOptions"];
                string outDir = (string)options?["outDir"];
                string rootDir = (string)options?["rootDir"];
                if (string.IsNullOrEmpty(outDir) || string.IsNullOrEmpty(rootDir))
                {
                    RegisterException($"{warnMessage} \"outDir\" and \"rootDir\" must be set in \"{_absolutePathConfigFile}\".",
                        typeof(ArgumentNullException));
                    return false;
                }
                string configDirectory = Path.GetDirectoryName(_absolutePathConfigFile);
                _absolutePathOutDir = Path.GetFullPath(Path.Combine(configDirectory, outDir));
                _absolutePathRootDir = Path.GetFullPath(Path.Combine(configDirectory, rootDir));
                return true;
            }
            catch (Exception ex)
            {
                RegisterException(ex);
                return false;
            }
        }

        /// <summary>
        /// Concatenates the compiled scripts into the bundle file, in the order the compiler loads the sources.
        /// That order keeps base classes ahead of derived classes.
        /// </summary>
        private bool CreateBundle(string compilerPath, string warnMessage)
        {
            try
            {
                Uri rootUri = new Uri(_absolutePathRootDir.TrimEnd('\\') + "\\");
                IEnumerable<string> scripts = ListSourceFiles(compilerPath)
                    .Where(f => f.EndsWith(".ts", StringComparison.OrdinalIgnoreCase) && !f.EndsWith(".d.ts", StringComparison.OrdinalIgnoreCase))
                    .Select(f => Uri.UnescapeDataString(rootUri.MakeRelativeUri(new Uri(f)).ToString()).Replace('/', '\\'))
                    .Select(f => Path.Combine(_absolutePathOutDir, Path.ChangeExtension(f, ".js")))
                    .Select(File.ReadAllText);
                File.WriteAllText(_absolutePathDestFile, string.Join("\n", scripts));
                return true;
            }
            catch (Exception ex)
            {
                RegisterException(ex);
                return false;
            }
        }

        /// <summary>
        /// Bundles the entry file and its imports into the bundle file with esbuild, as one IIFE script.
        /// </summary>
        private bool RunEsbuild(string warnMessage)
        {
            string esbuildPath = Path.Combine(_baseDirPath, "Bin", "Esbuild", "esbuild.exe");
            if (!File.Exists(esbuildPath))
            {
                RegisterException($"{warnMessage} Cannot find the esbuild executable on the path \"{esbuildPath}\".",
                    typeof(FileNotFoundException));
                return false;
            }

            using (Process process = Process.Start(new ProcessStartInfo()
            {
                FileName = esbuildPath,
                Arguments = $"\"{_absolutePathEntryFile}\" --bundle --format=iife --target=es2021 --log-level=error --outfile=\"{_absolutePathDestFile}\"",
                RedirectStandardError = true,
                UseShellExecute = false,
                WorkingDirectory = _baseDirPath,
                CreateNoWindow = true
            }))
            {
                string errors = process.StandardError.ReadToEnd();
                if (!process.WaitForExit(_compilerTimeOutSeconds * 1000))
                {
                    process.Kill();
                    RegisterException($"{warnMessage} esbuild timeout expired. Entry file: \"{_absolutePathEntryFile}\".", typeof(TimeoutException));
                    return false;
                }
                if (process.ExitCode != 0)
                {
                    RegisterException($"{warnMessage} esbuild ended with code {process.ExitCode}. {errors}", typeof(Exception));
                    return false;
                }
            }
            return true;
        }

        private IEnumerable<string> ListSourceFiles(string compilerPath)
        {
            using (Process process = Process.Start(new ProcessStartInfo()
            {
                FileName = compilerPath,
                Arguments = $"--project \"{_absolutePathConfigFile}\" --listFilesOnly",
                RedirectStandardOutput = true,
                UseShellExecute = false,
                WorkingDirectory = _baseDirPath,
                CreateNoWindow = true
            }))
            {
                string output = process.StandardOutput.ReadToEnd();
                process.WaitForExit(_compilerTimeOutSeconds * 1000);
                return output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            }
        }

        public void SetSourceLast()
        {
            _lc.EnterWriteLock();
            _recompile = false;
            _lc.ExitWriteLock();
        }

        public void SetSourceChanged()
        {
            _lc.EnterWriteLock();
            _recompile = true;
            _lc.ExitWriteLock();
        }

        public bool IsSourceChanged()
        {
            _lc.EnterReadLock();
            bool result = _recompile;
            _lc.ExitReadLock();
            return result;
        }
    }
}