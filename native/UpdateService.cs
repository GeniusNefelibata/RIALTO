using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Rialto
{
    public class UpdateInfo
    {
        public string CurrentVersion = UpdateService.CurrentVersion;
        public string LatestVersion = "";
        public string TagName = "";
        public string ReleaseName = "";
        public string ReleaseNotes = "";
        public string HtmlUrl = "";
        public string AssetName = "";
        public string AssetUrl = "";
        public long AssetSize;
        public string Sha256Url = "";
        public bool HasUpdate;
    }

    public class UpdateProgress
    {
        public string Stage = "";
        public long BytesReceived;
        public long TotalBytes;
        public double Percent;
    }

    public class StagedUpdate
    {
        public string WorkRoot = "";
        public string PayloadDir = "";
    }

    public static class UpdateService
    {
        public const string CurrentVersion = "1.1.0";
        public const string RepoOwner = "GeniusNefelibata";
        public const string RepoName = "RIALTO";
        public const string RepoUrl = "https://github.com/GeniusNefelibata/RIALTO";
        private const string LatestApiUrl = "https://api.github.com/repos/GeniusNefelibata/RIALTO/releases/latest";
        private const string ListApiUrl = "https://api.github.com/repos/GeniusNefelibata/RIALTO/releases?per_page=1";

        private static readonly Regex SemverRegex = new Regex(@"v?(\d+\.\d+(?:\.\d+)?)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static HttpClient CreateClient(int timeoutSeconds)
        {
            var handler = new HttpClientHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
                UseProxy = true,
                AllowAutoRedirect = true
            };
            var client = new HttpClient(handler);
            client.Timeout = TimeSpan.FromSeconds(timeoutSeconds);
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "RIALTO-Windows/" + CurrentVersion);
            client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/vnd.github+json");
            client.DefaultRequestHeaders.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
            return client;
        }

        public static async Task<UpdateInfo> CheckForUpdateAsync(CancellationToken ct = default(CancellationToken))
        {
            using (var client = CreateClient(18))
            {
                string json = null;
                using (var resp = await client.GetAsync(LatestApiUrl, ct))
                {
                    if (resp.IsSuccessStatusCode)
                    {
                        json = await resp.Content.ReadAsStringAsync();
                    }
                    else if ((int)resp.StatusCode == 404)
                    {
                        using (var listResp = await client.GetAsync(ListApiUrl, ct))
                        {
                            if (!listResp.IsSuccessStatusCode)
                                throw new Exception("GitHub 接口返回状态码 " + (int)listResp.StatusCode);
                            string arrJson = await listResp.Content.ReadAsStringAsync();
                            var serList = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                            var arr = serList.DeserializeObject(arrJson) as object[];
                            if (arr == null || arr.Length == 0)
                                throw new Exception("仓库暂未发布任何 Release 版本");
                            Dictionary<string, object> chosenRel = null;
                            foreach (var relObj in arr)
                            {
                                var rd = relObj as Dictionary<string, object>;
                                if (rd == null) continue;
                                if (JsonHelper.Bool(rd, "draft", false) || JsonHelper.Bool(rd, "prerelease", false)) continue;
                                chosenRel = rd;
                                break;
                            }
                            if (chosenRel == null)
                                throw new Exception("仓库暂未发布任何正式 Release 版本");
                            return ParseReleaseDict(chosenRel);
                        }
                    }
                    else
                    {
                        throw new Exception("GitHub 接口返回状态码 " + (int)resp.StatusCode);
                    }
                }

                var ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                var dict = ser.DeserializeObject(json) as Dictionary<string, object>;
                if (dict == null) throw new Exception("无法解析 GitHub Release 响应");
                return ParseReleaseDict(dict);
            }
        }

        public static UpdateInfo ParseReleaseDict(Dictionary<string, object> dict)
        {
            if (dict == null) return new UpdateInfo { CurrentVersion = CurrentVersion, HtmlUrl = RepoUrl + "/releases" };
            var info = new UpdateInfo
            {
                CurrentVersion = CurrentVersion,
                TagName = JsonHelper.Str(dict, "tag_name"),
                ReleaseName = JsonHelper.Str(dict, "name"),
                ReleaseNotes = JsonHelper.Str(dict, "body"),
                HtmlUrl = JsonHelper.Str(dict, "html_url")
            };
            if (string.IsNullOrEmpty(info.HtmlUrl))
                info.HtmlUrl = RepoUrl + "/releases";

            var assets = dict.ContainsKey("assets") ? dict["assets"] as object[] : null;
            Dictionary<string, object> winAsset = null;
            Dictionary<string, object> fallbackZip = null;
            if (assets != null)
            {
                foreach (var obj in assets)
                {
                    var a = obj as Dictionary<string, object>;
                    if (a == null) continue;
                    string name = JsonHelper.Str(a, "name");
                    string lower = name.ToLowerInvariant();
                    string url = JsonHelper.Str(a, "browser_download_url");
                    if (string.IsNullOrEmpty(url)) continue;

                    if (lower == "sha256sums.txt")
                    {
                        info.Sha256Url = url;
                        continue;
                    }
                    if (lower.Contains("sha256") && string.IsNullOrEmpty(info.Sha256Url))
                    {
                        info.Sha256Url = url;
                        continue;
                    }
                    if (lower.EndsWith(".zip"))
                    {
                        if (lower.Contains("win") && winAsset == null)
                            winAsset = a;
                        else if (!lower.Contains("mac") && !lower.Contains("darwin") && !lower.Contains("linux") && !lower.Contains("android") && !lower.Contains("ios") && fallbackZip == null)
                            fallbackZip = a;
                    }
                }
            }
            var chosen = winAsset ?? fallbackZip;
            if (chosen != null)
            {
                info.AssetName = JsonHelper.Str(chosen, "name");
                info.AssetUrl = JsonHelper.Str(chosen, "browser_download_url");
                info.AssetSize = JsonHelper.Long(chosen, "size");
            }

            // Prefer version embedded in the platform asset name, fallback to release tag
            string parsedVer = ExtractVersion(info.AssetName);
            if (string.IsNullOrEmpty(parsedVer))
                parsedVer = ExtractVersion(info.TagName);
            if (string.IsNullOrEmpty(parsedVer))
                parsedVer = info.TagName.TrimStart('v', 'V');

            info.LatestVersion = parsedVer;
            info.HasUpdate = !string.IsNullOrEmpty(info.LatestVersion) &&
                             CompareVersions(info.LatestVersion, CurrentVersion) > 0;
            return info;
        }

        public static string ExtractVersion(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            var matches = SemverRegex.Matches(text);
            if (matches.Count == 0) return "";
            // Take the last version-like token (e.g., RIALTO-Windows-x64-v1.0.0.zip -> 1.0.0)
            return matches[matches.Count - 1].Groups[1].Value;
        }

        public static int CompareVersions(string a, string b)
        {
            int[] pa = ParseVersionParts(a);
            int[] pb = ParseVersionParts(b);
            int len = Math.Max(pa.Length, pb.Length);
            for (int i = 0; i < len; i++)
            {
                int va = i < pa.Length ? pa[i] : 0;
                int vb = i < pb.Length ? pb[i] : 0;
                if (va != vb) return va.CompareTo(vb);
            }
            return 0;
        }

        private static int[] ParseVersionParts(string v)
        {
            if (string.IsNullOrEmpty(v)) return new[] { 0 };
            string clean = v.Trim().TrimStart('v', 'V');
            int dash = clean.IndexOf('-');
            if (dash > 0) clean = clean.Substring(0, dash);
            string[] segs = clean.Split('.');
            var list = new List<int>();
            foreach (var s in segs)
            {
                int n;
                if (int.TryParse(s, out n)) list.Add(n);
                else list.Add(0);
            }
            return list.Count > 0 ? list.ToArray() : new[] { 0 };
        }

        public static async Task<StagedUpdate> DownloadAndStageAsync(UpdateInfo info, IProgress<UpdateProgress> progress, CancellationToken ct)
        {
            if (info == null || string.IsNullOrEmpty(info.AssetUrl))
                throw new Exception("当前 Release 未附带 Windows (.zip) 安装包，请前往发布页手动查看。");

            string workRoot = Path.Combine(Path.GetTempPath(), "RIALTO-Update-" + DateTime.Now.ToString("yyyyMMddHHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 6));
            string zipPath = Path.Combine(workRoot, "update.zip");
            string extractDir = Path.Combine(workRoot, "extracted");
            Directory.CreateDirectory(workRoot);
            bool succeeded = false;
            try
            {
                using (var client = CreateClient(300))
                {
                    if (progress != null)
                        progress.Report(new UpdateProgress { Stage = "正在连接 GitHub 下载安装包…", Percent = 0 });

                    using (var resp = await client.GetAsync(info.AssetUrl, HttpCompletionOption.ResponseHeadersRead, ct))
                    {
                        if (!resp.IsSuccessStatusCode)
                            throw new Exception("下载安装包失败（HTTP " + (int)resp.StatusCode + "）");

                        long total = resp.Content.Headers.ContentLength ?? info.AssetSize;
                        long received = 0;
                        var buffer = new byte[65536];
                        var sw = Stopwatch.StartNew();
                        long lastReportMs = 0;

                        using (var netStream = await resp.Content.ReadAsStreamAsync())
                        using (var fs = File.Create(zipPath))
                        {
                            while (true)
                            {
                                int n = await netStream.ReadAsync(buffer, 0, buffer.Length, ct);
                                if (n <= 0) break;
                                await fs.WriteAsync(buffer, 0, n, ct);
                                received += n;

                                long nowMs = sw.ElapsedMilliseconds;
                                if (progress != null && (nowMs - lastReportMs > 120 || (total > 0 && received >= total)))
                                {
                                    lastReportMs = nowMs;
                                    double pct = total > 0 ? Math.Min(100.0, received * 100.0 / total) : 0;
                                    progress.Report(new UpdateProgress
                                    {
                                        Stage = "正在下载 " + info.AssetName,
                                        BytesReceived = received,
                                        TotalBytes = total,
                                        Percent = pct
                                    });
                                }
                            }
                        }
                    }

                    // Fail-closed SHA-256 verification whenever Release publishes SHA256SUMS.txt
                    if (!string.IsNullOrEmpty(info.Sha256Url))
                    {
                        if (progress != null)
                            progress.Report(new UpdateProgress { Stage = "正在校验 SHA-256 完整性…", Percent = 100 });
                        using (var shaResp = await client.GetAsync(info.Sha256Url, ct))
                        {
                            if (!shaResp.IsSuccessStatusCode)
                                throw new Exception("无法下载 SHA-256 校验文件（HTTP " + (int)shaResp.StatusCode + "），已中止更新。");
                            string sums = await shaResp.Content.ReadAsStringAsync();
                            string expected = FindExpectedSha256(sums, info.AssetName);
                            if (string.IsNullOrEmpty(expected))
                                throw new Exception("SHA-256 校验清单中未找到对应安装包条目，已中止更新。");
                            string actual = ComputeSha256(zipPath);
                            if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                                throw new Exception("SHA-256 校验不匹配，安装包可能下载不完整，请重试。");
                        }
                    }
                }

                if (progress != null)
                    progress.Report(new UpdateProgress { Stage = "正在解压安装包…", Percent = 100 });

                await Task.Run(delegate
                {
                    ExtractZipSafe(zipPath, extractDir, ct);
                }, ct);

                string payloadDir = FindPayloadDirectory(extractDir);
                if (string.IsNullOrEmpty(payloadDir))
                    throw new Exception("安装包中未找到 RIALTO.exe，无法自动更新。");

                // Never overwrite user's personal userdata folder even if a zip ever contained one
                string stagedUserData = Path.Combine(payloadDir, "userdata");
                if (Directory.Exists(stagedUserData))
                {
                    try { Directory.Delete(stagedUserData, true); } catch { }
                }

                succeeded = true;
                return new StagedUpdate { WorkRoot = workRoot, PayloadDir = payloadDir };
            }
            finally
            {
                if (!succeeded)
                {
                    try { if (Directory.Exists(workRoot)) Directory.Delete(workRoot, true); } catch { }
                }
            }
        }

        private static void ExtractZipSafe(string zipPath, string extractDir, CancellationToken ct)
        {
            Directory.CreateDirectory(extractDir);
            string fullRoot = Path.GetFullPath(extractDir);
            if (!fullRoot.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal))
                fullRoot += Path.DirectorySeparatorChar;

            using (var archive = ZipFile.OpenRead(zipPath))
            {
                foreach (var entry in archive.Entries)
                {
                    ct.ThrowIfCancellationRequested();
                    string rel = (entry.FullName ?? "").Replace('/', Path.DirectorySeparatorChar);
                    if (string.IsNullOrEmpty(rel)) continue;
                    string destPath = Path.GetFullPath(Path.Combine(fullRoot, rel));
                    if (!destPath.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
                        throw new Exception("安装包包含非法路径条目，已中止解压。");

                    if (entry.FullName.EndsWith("/", StringComparison.Ordinal) || entry.FullName.EndsWith("\\", StringComparison.Ordinal))
                    {
                        Directory.CreateDirectory(destPath);
                    }
                    else
                    {
                        string parent = Path.GetDirectoryName(destPath);
                        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                        entry.ExtractToFile(destPath, true);
                    }
                }
            }
        }

        private static string FindExpectedSha256(string sumsText, string assetName)
        {
            if (string.IsNullOrEmpty(sumsText) || string.IsNullOrEmpty(assetName)) return "";
            string[] lines = sumsText.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var raw in lines)
            {
                string line = raw.Trim();
                var m = Regex.Match(line, @"^([0-9a-fA-F]{64})\s+\*?(.+)$");
                if (m.Success)
                {
                    string fname = m.Groups[2].Value.Trim();
                    if (string.Equals(Path.GetFileName(fname), assetName, StringComparison.OrdinalIgnoreCase))
                        return m.Groups[1].Value.ToLowerInvariant();
                }
            }
            return "";
        }

        private static string ComputeSha256(string filePath)
        {
            using (var sha = SHA256.Create())
            using (var fs = File.OpenRead(filePath))
            {
                byte[] hash = sha.ComputeHash(fs);
                var sb = new StringBuilder(64);
                foreach (byte b in hash) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }

        private static string FindPayloadDirectory(string extractDir)
        {
            if (File.Exists(Path.Combine(extractDir, "RIALTO.exe")))
                return extractDir;
            foreach (var sub in Directory.GetDirectories(extractDir))
            {
                if (File.Exists(Path.Combine(sub, "RIALTO.exe")))
                    return sub;
            }
            return null;
        }

        public static void ApplyStagedUpdateAndRestart(StagedUpdate staged)
        {
            if (staged == null || string.IsNullOrEmpty(staged.PayloadDir) || string.IsNullOrEmpty(staged.WorkRoot))
                throw new Exception("更新暂存目录无效。");

            string appDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\', '/');
            string payloadDir = staged.PayloadDir.TrimEnd('\\', '/');
            string workRoot = staged.WorkRoot.TrimEnd('\\', '/');
            string workLeaf = Path.GetFileName(workRoot) ?? "";
            if (!workLeaf.StartsWith("RIALTO-Update-", StringComparison.OrdinalIgnoreCase))
                throw new Exception("更新暂存目录安全校验失败。");

            string scriptPath = Path.Combine(workRoot, "apply-update.ps1");
            int currentPid = Process.GetCurrentProcess().Id;

            string ps =
                "param([int]$AppPid, [string]$SrcDir, [string]$DstDir, [string]$CleanDir)\r\n" +
                "$ErrorActionPreference = 'SilentlyContinue'\r\n" +
                "for ($i = 0; $i -lt 60; $i++) {\r\n" +
                "  $p = Get-Process -Id $AppPid -ErrorAction SilentlyContinue\r\n" +
                "  if (-not $p) { break }\r\n" +
                "  Start-Sleep -Milliseconds 300\r\n" +
                "}\r\n" +
                "Start-Sleep -Milliseconds 400\r\n" +
                "$srcRoot = [IO.Path]::GetFullPath($SrcDir).TrimEnd('\\', '/') + '\\'\r\n" +
                "$failed = New-Object System.Collections.Generic.List[string]\r\n" +
                "Get-ChildItem -LiteralPath $SrcDir -Recurse -File -Force | ForEach-Object {\r\n" +
                "  $full = [IO.Path]::GetFullPath($_.FullName)\r\n" +
                "  if (-not $full.StartsWith($srcRoot, [StringComparison]::OrdinalIgnoreCase)) { return }\r\n" +
                "  $rel = $full.Substring($srcRoot.Length)\r\n" +
                "  if ($rel -ieq 'userdata' -or $rel.StartsWith('userdata\\', [StringComparison]::OrdinalIgnoreCase)) { return }\r\n" +
                "  $target = Join-Path $DstDir $rel\r\n" +
                "  $targetDir = Split-Path -Parent $target\r\n" +
                "  if ($targetDir -and -not (Test-Path -LiteralPath $targetDir)) { New-Item -ItemType Directory -Path $targetDir -Force | Out-Null }\r\n" +
                "  $copied = $false\r\n" +
                "  for ($r = 0; $r -lt 15; $r++) {\r\n" +
                "    try {\r\n" +
                "      Copy-Item -LiteralPath $_.FullName -Destination $target -Force -ErrorAction Stop\r\n" +
                "      $copied = $true\r\n" +
                "      break\r\n" +
                "    } catch {\r\n" +
                "      Start-Sleep -Milliseconds 400\r\n" +
                "    }\r\n" +
                "  }\r\n" +
                "  if (-not $copied) { $failed.Add($rel) }\r\n" +
                "}\r\n" +
                "if ($failed.Count -gt 0) {\r\n" +
                "  try {\r\n" +
                "    Add-Type -AssemblyName PresentationFramework\r\n" +
                "    [System.Windows.MessageBox]::Show(\"部分文件被占用未能替换：`r`n\" + ($failed -join ', ') + \"`r`n`r`n请完全退出 RIALTO 后重新更新。\", 'RIALTO 更新提示', 'OK', 'Warning') | Out-Null\r\n" +
                "  } catch {}\r\n" +
                "}\r\n" +
                "$exe = Join-Path $DstDir 'RIALTO.exe'\r\n" +
                "if (Test-Path -LiteralPath $exe) { Start-Process -FilePath $exe -WorkingDirectory $DstDir }\r\n" +
                "Start-Sleep -Seconds 2\r\n" +
                "$tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\\', '/') + '\\'\r\n" +
                "$cleanFull = [IO.Path]::GetFullPath($CleanDir).TrimEnd('\\', '/')\r\n" +
                "$cleanLeaf = Split-Path -Leaf $cleanFull\r\n" +
                "if ($cleanFull.StartsWith($tempRoot, [StringComparison]::OrdinalIgnoreCase) -and $cleanLeaf -like 'RIALTO-Update-*') {\r\n" +
                "  Remove-Item -LiteralPath $cleanFull -Recurse -Force -ErrorAction SilentlyContinue\r\n" +
                "}\r\n";

            File.WriteAllText(scriptPath, ps, new UTF8Encoding(true));

            bool needElevation = !CanWriteDirectory(appDir);
            string args = string.Format(
                "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{0}\" -AppPid {1} -SrcDir \"{2}\" -DstDir \"{3}\" -CleanDir \"{4}\"",
                scriptPath, currentPid, payloadDir, appDir, workRoot);

            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = args,
                UseShellExecute = needElevation,
                CreateNoWindow = !needElevation,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            if (needElevation) psi.Verb = "runas";
            Process.Start(psi);
        }

        private static bool CanWriteDirectory(string dir)
        {
            try
            {
                string probe = Path.Combine(dir, ".rialto-update-probe-" + Guid.NewGuid().ToString("N"));
                File.WriteAllText(probe, "ok");
                File.Delete(probe);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
