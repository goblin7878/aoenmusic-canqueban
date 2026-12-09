using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using TMPro;
using UnityEngine;

namespace Muonium.Peak.WorldLyrics
{
    /// <summary>
    /// 运行时生成的 TMP SDF 字体资产（照 PeakMusic 的 FileFont / ReleaseAsset）：主字体从系统字体文件用
    /// TMP_FontAsset.CreateFontAsset 现建，其余候选进 fallbackFontAssetTable；不做预制体、不读工程内资源。
    /// 只在主线程调用。本类拥有它创建的每个资产，Release 按 PeakMusic 的顺序（atlas 贴图 → material → asset）逐个释放。
    /// </summary>
    internal sealed class WorldLyricsFont
    {
        /// <summary>
        /// 候选字体文件名，按优先级排：雅黑 → 雅黑粗 → 黑体 → 宋体 → Arial Unicode。
        /// 与 PeakMusic FontLibrary.Preferred 的前几项一致，路径由 SpecialFolder.Fonts 拼出。
        /// </summary>
        private static readonly string[] Candidates =
        {
            "msyhbd.ttc",
            "msyh.ttc",
            "Dengb.ttf",
            "Deng.ttf",
            "simhei.ttf",
            "simsun.ttc",
            "arialuni.ttf",
        };

        /// <summary>设置页可循环选择的内置字体文件名（顺序即默认优先级）。</summary>
        internal static string[] FontChoices
        {
            get { return (string[])Candidates.Clone(); }
        }

        /// <summary>SpecialFolder.Fonts 取不到时的兜底目录（Windows 固定位置）。</summary>
        private const string FontsFolderFallback = "C:\\Windows\\Fonts";

        /// <summary>取样点大小 / 图集内边距 / 图集尺寸：与 PeakMusic FileFont 的 64 / 8 / 1024 / 1024 逐个对齐。</summary>
        private const int SamplingPointSize = 64;
        private const int AtlasPadding = 8;
        private const int AtlasWidth = 1024;
        private const int AtlasHeight = 1024;

        /// <summary>GlyphRenderMode 的 4165 是 SDFAA_HINTED，PeakMusic 用同一个字面量。</summary>
        private const int SdfRenderMode = 4165;

        /// <summary>
        /// TMP_FontAsset.CreateFontAsset(7 参数) 与它的 GlyphRenderMode 枚举。枚举定义在
        /// UnityEngine.TextCoreFontEngineModule，而本工程 csproj 目前只引用了 Unity.TextMeshPro
        /// （Boundary 不允许改 csproj），所以这里按签名反射拿一次；补上那条 Reference 之后可以直接调。
        /// </summary>
        private static MethodInfo _createFontAsset;
        private static Type _glyphRenderMode;
        private static bool _reflectionTried;

        private readonly List<TMP_FontAsset> _owned = new List<TMP_FontAsset>();
        private TMP_FontAsset _main;
        private string _mainFile = string.Empty;
        private string _chain = string.Empty;

        internal TMP_FontAsset Main
        {
            get { return _main; }
        }

        /// <summary>实际加载成功的主字体文件名（不含目录）。</summary>
        internal string MainFileName
        {
            get { return _mainFile; }
        }

        /// <summary>主字体文件名与回退链，只用于日志。</summary>
        internal string Description
        {
            get
            {
                return _mainFile + (_chain.Length > 0 ? "（回退链 " + _chain + "）" : "（无回退字体）");
            }
        }

        /// <summary>旧签名：无偏好字体，按内置候选顺序建。</summary>
        internal static WorldLyricsFont TryCreate(Action<string> log)
        {
            return TryCreate(null, log);
        }

        /// <summary>
        /// 建字体。preferred 先试，失败后按内置候选顺序回退；候选去重（忽略大小写）。
        /// 一份都建不起来就返回 null（调用方据此整体降级到 uGUI Text），并把每一次失败写进日志。
        /// </summary>
        internal static WorldLyricsFont TryCreate(string preferred, Action<string> log)
        {
            string folder = ResolveFontsFolder(log);
            var font = new WorldLyricsFont();
            string preferredName = NormalizeFontName(preferred);
            if (preferredName.Length > 0)
            {
                Note(log, "world lyrics: preferred font '" + preferredName + "', resolving in " + folder);
            }

            List<string> wanted = BuildCandidateList(preferredName);
            for (int i = 0; i < wanted.Count; i++)
            {
                string name = wanted[i];
                string path = Combine(folder, name);
                if (path == null || !File.Exists(path))
                {
                    Note(log, "world lyrics: font '" + name + "' not found in " + folder + ", trying next candidate");
                    continue;
                }

                TMP_FontAsset asset = Load(path, log);
                if (asset == null) continue;

                font._main = asset;
                font._mainFile = name;
                font._owned.Add(asset);
                break;
            }

            if (font._main == null)
            {
                Note(log, "world lyrics: no usable TMP font (tried " + string.Join(" / ", wanted.ToArray()) + ")");
                font.Release();
                return null;
            }

            if (preferredName.Length > 0 && !string.Equals(preferredName, font._mainFile, StringComparison.OrdinalIgnoreCase))
            {
                Note(log, "world lyrics: preferred font '" + preferredName + "' unavailable, fell back to '" + font._mainFile + "'");
            }

            font.AddFallbacks(folder, wanted, log);
            Note(log, "world lyrics: TMP font '" + font.Description
                + "' generated at runtime (SDF " + SamplingPointSize + "pt, atlas " + AtlasWidth + "x" + AtlasHeight + ")");
            return font;
        }

        /// <summary>preferred 排第一，其余候选按顺序补上，忽略大小写去重。</summary>
        private static List<string> BuildCandidateList(string preferred)
        {
            var list = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrEmpty(preferred) && seen.Add(preferred)) list.Add(preferred);
            for (int i = 0; i < Candidates.Length; i++)
            {
                if (seen.Add(Candidates[i])) list.Add(Candidates[i]);
            }
            return list;
        }

        /// <summary>配置里可能带路径或空白，统一成纯文件名。</summary>
        private static string NormalizeFontName(string value)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;
            string name = value.Trim();
            if (name.Length == 0) return string.Empty;
            try
            {
                string leaf = Path.GetFileName(name);
                if (!string.IsNullOrEmpty(leaf)) return leaf;
            }
            catch (Exception) { }
            return name;
        }

        /// <summary>
        /// 回退链：其余候选文件逐个建成 TMP 资产挂到 fallbackFontAssetTable，并把 isMultiAtlasTexturesEnabled 打开，
        /// 免得生僻字/日韩字在动态图集第一次扩容时掉字（PeakMusic 第 690–754 行同一套做法）。
        /// </summary>
        private void AddFallbacks(string folder, List<string> wanted, Action<string> log)
        {
            var fallbacks = new List<TMP_FontAsset>();
            var names = new List<string>();
            for (int i = 0; i < wanted.Count; i++)
            {
                if (string.Equals(wanted[i], _mainFile, StringComparison.OrdinalIgnoreCase)) continue;

                string path = Combine(folder, wanted[i]);
                if (path == null || !File.Exists(path)) continue;

                TMP_FontAsset asset = Load(path, log);
                if (asset == null) continue;

                _owned.Add(asset);
                fallbacks.Add(asset);
                names.Add(wanted[i]);
            }

            if (fallbacks.Count == 0) return;

            try
            {
                _main.fallbackFontAssetTable = fallbacks;
                _main.isMultiAtlasTexturesEnabled = true;
                _chain = string.Join(" → ", names.ToArray());
            }
            catch (Exception e)
            {
                Note(log, "world lyrics: font fallback chain failed: " + e.GetType().Name + ": " + e.Message);
            }
        }

        /// <summary>
        /// 单个字体文件 → TMP 资产。参数与 PeakMusic FileFont 完全一致；材质不可用（shader 不支持）的资产当场释放，
        /// 免得后面挂到行上才炸。
        /// </summary>
        private static TMP_FontAsset Load(string path, Action<string> log)
        {
            if (!EnsureCreateFontAsset(log)) return null;

            TMP_FontAsset asset = null;
            try
            {
                object renderMode = Enum.ToObject(_glyphRenderMode, SdfRenderMode);
                asset = (TMP_FontAsset)_createFontAsset.Invoke(null, new object[]
                {
                    path, 0, SamplingPointSize, AtlasPadding, renderMode, AtlasWidth, AtlasHeight,
                });
                if (asset == null)
                {
                    Note(log, "world lyrics: CreateFontAsset('" + Path.GetFileName(path) + "') returned null");
                    return null;
                }

                if (asset.material == null || asset.material.shader == null || !asset.material.shader.isSupported)
                {
                    Note(log, "world lyrics: font '" + Path.GetFileName(path) + "' has no usable material/shader, discarded");
                    ReleaseAsset(asset);
                    return null;
                }

                // 动态图集：字形第一次出现时现烘，否则中文只会剩个方块。
                try { asset.atlasPopulationMode = AtlasPopulationMode.Dynamic; } catch (Exception) { }
                try { asset.isMultiAtlasTexturesEnabled = true; } catch (Exception) { }
                return asset;
            }
            catch (Exception e)
            {
                Note(log, "world lyrics: CreateFontAsset('" + Path.GetFileName(path) + "') failed: "
                    + e.GetType().Name + ": " + e.Message);
                if (asset != null) ReleaseAsset(asset);
                return null;
            }
        }

        /// <summary>
        /// 释放本类建的全部资产。顺序照 PeakMusic ReleaseAsset：先 atlas 贴图，再 material，最后 asset；
        /// 每一个都单独兜异常，一个坏资产不能拦住其余释放。
        /// </summary>
        internal void Release()
        {
            if (_main != null)
            {
                try { _main.fallbackFontAssetTable = null; } catch (Exception) { }
            }

            for (int i = 0; i < _owned.Count; i++)
            {
                try { ReleaseAsset(_owned[i]); }
                catch (Exception) { }
            }

            _owned.Clear();
            _main = null;
            _mainFile = string.Empty;
            _chain = string.Empty;
        }

        private static void ReleaseAsset(TMP_FontAsset asset)
        {
            if (asset == null) return;

            Texture2D[] atlasTextures = asset.atlasTextures;
            if (atlasTextures != null)
            {
                for (int i = 0; i < atlasTextures.Length; i++)
                {
                    Texture2D texture = atlasTextures[i];
                    if (texture != null) UnityEngine.Object.Destroy(texture);
                }
            }

            if (asset.material != null) UnityEngine.Object.Destroy(asset.material);
            UnityEngine.Object.Destroy(asset);
        }

        /// <summary>按签名定位 CreateFontAsset(string, int, int, int, GlyphRenderMode, int, int)，找不到就放弃 TMP。</summary>
        private static bool EnsureCreateFontAsset(Action<string> log)
        {
            if (_reflectionTried) return _createFontAsset != null;
            _reflectionTried = true;

            try
            {
                MethodInfo[] methods = typeof(TMP_FontAsset).GetMethods(BindingFlags.Public | BindingFlags.Static);
                for (int i = 0; i < methods.Length; i++)
                {
                    MethodInfo method = methods[i];
                    if (!string.Equals(method.Name, "CreateFontAsset", StringComparison.Ordinal)) continue;

                    ParameterInfo[] parameters = method.GetParameters();
                    if (parameters.Length != 7) continue;
                    if (parameters[0].ParameterType != typeof(string)) continue;
                    if (parameters[1].ParameterType != typeof(int)) continue;
                    if (!parameters[4].ParameterType.IsEnum) continue;

                    _createFontAsset = method;
                    _glyphRenderMode = parameters[4].ParameterType;
                    break;
                }
            }
            catch (Exception e)
            {
                Note(log, "world lyrics: CreateFontAsset lookup failed: " + e.GetType().Name + ": " + e.Message);
            }

            if (_createFontAsset == null)
            {
                Note(log, "world lyrics: TMP_FontAsset.CreateFontAsset(string, int, int, int, GlyphRenderMode, int, int) "
                    + "not found in Unity.TextMeshPro — cannot build a runtime SDF font");
            }
            return _createFontAsset != null;
        }

        private static string ResolveFontsFolder(Action<string> log)
        {
            try
            {
                string folder = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
                if (!string.IsNullOrEmpty(folder) && Directory.Exists(folder)) return folder;
                Note(log, "world lyrics: SpecialFolder.Fonts unavailable ('" + folder + "'), using " + FontsFolderFallback);
            }
            catch (Exception e)
            {
                Note(log, "world lyrics: SpecialFolder.Fonts failed: " + e.GetType().Name + ", using " + FontsFolderFallback);
            }
            return FontsFolderFallback;
        }

        private static string Combine(string folder, string file)
        {
            if (string.IsNullOrEmpty(folder) || string.IsNullOrEmpty(file)) return null;
            try
            {
                return Path.Combine(folder, file);
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static void Note(Action<string> log, string message)
        {
            if (log == null) return;
            try
            {
                log(message);
            }
            catch (Exception)
            {
                // 日志通道自身出错不能反过来打断建牌。
            }
        }
    }
}


