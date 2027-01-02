using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Text;
using System.Text.RegularExpressions;
using HarmonyLib;
using RimTalk.UI;
using RimTalk.Util;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace RimTalkDynamicColors
{
    // ==========================================
    // v1.1.3 - 新增自定义符号样式
    // ==========================================

    // ==========================================
    // 1. 数据结构
    // ==========================================
    public class ColorEntry : IExposable
    {
        public string text = "";
        public Color color = Color.white;
        public bool isBold = false;
        public ColorEntry() { }
        public ColorEntry(string text, Color color, bool isBold = false) { this.text = text ?? ""; this.color = color; this.isBold = isBold; }
        public void ExposeData() { Scribe_Values.Look(ref text, "text", ""); Scribe_Values.Look(ref color, "color", Color.white); Scribe_Values.Look(ref isBold, "isBold", false); }
    }

    public struct StyleData { public Color color; public bool isBold; public StyleData(Color c, bool b) { color = c; isBold = b; } }

    public class BracketStyleEntry : IExposable
    {
        public string openSymbol = "";
        public string closeSymbol = "";
        public Color color = new Color(0.6f, 0.6f, 0.6f, 1f);
        public bool isBold = false;
        public bool isItalic = false;
        public BracketStyleEntry() { }
        public BracketStyleEntry(string open, string close, Color c, bool bold = false, bool italic = false) { openSymbol = open ?? ""; closeSymbol = close ?? ""; color = c; isBold = bold; isItalic = italic; }
        public void ExposeData() { Scribe_Values.Look(ref openSymbol, "openSymbol", ""); Scribe_Values.Look(ref closeSymbol, "closeSymbol", ""); Scribe_Values.Look(ref color, "color", new Color(0.6f, 0.6f, 0.6f, 1f)); Scribe_Values.Look(ref isBold, "isBold", false); Scribe_Values.Look(ref isItalic, "isItalic", false); }
    }

    public struct RainbowCacheEntry { public string cachedText; public float lastUpdateTime; }

    public class LogItem
    {
        public string Timestamp;
        public string PawnName;
        public string Content;
        public string CleanContent;
        public string OriginalContent;
        public Color NameColor;
        public bool NameBold;
        public object SourceObject;

        // [新增] 记录讲话的Pawn实体，用于绘制头像
        public Pawn SpeakerPawn;
        public Pawn RecipientPawn;
        public string RecipientName;
        public Guid TalkId;
    }

    // ==========================================
    // 2. 设置类
    // ==========================================
    public class DynamicColorSettings : ModSettings
    {
        public List<ColorEntry> nameEntries = new List<ColorEntry>();
        public List<ColorEntry> keywordEntries = new List<ColorEntry>();
        public List<BracketStyleEntry> bracketStyleEntries = new List<BracketStyleEntry>();

        public bool isGlobalEnabled = true;
        public bool showHistoryTab = true;

        // [新增] 是否在历史记录窗口显示头像
        public bool showAvatarInHistory = true;

        // 悬挂缩进（参考 RimTuber 弹幕窗）：记录窗内容首行从名字后开始，换行回卷到名字左端
        public bool hangIndentHistory = true;
        // 悬挂缩进：RimTalk 悬浮窗中每条对话首行从名字后开始，换行回卷到悬浮窗左端全宽
        public bool hangIndentOverlay = true;

public bool showDirectionalArrow = true;
        public bool showDirectionalArrowInHistory = true;
        public bool showDirectionalArrowVertical = false;
        public bool enableRelationEffects = true;
        public bool enableRelationEffectsInHistory = true;

        public bool enableRimTalkNameColoring = true;
        public bool enableChatColoring = true;
        public bool enableKeywordColoring = true;
        public bool enableBubblesSync = true;
        public bool enableNativeBubbleSupport = true;
        public bool autoExportHistory = false;
        public string customExportPath = "";

        public float historyWindowOpacity = 0.9f;

        public bool enableForPrisoners = true;
        public bool enableForSlaves = true;
        public bool enableForGuests = true;
        public bool enableForFriendlies = true;
        public bool enableForEnemies = true;

        public static readonly Color DefaultNonHumanColor = new Color(0.6f, 0.8f, 0.6f, 1f);
        public static readonly Color DefaultSelfTalkColor = new Color(0.6f, 0.6f, 0.6f, 1f);
        public static readonly Color DefaultKaomojiColor = new Color(0.8f, 0.8f, 0.8f, 0.8f);

        public bool enableForNonHumans = false;
        public Color nonHumanDefaultColor = DefaultNonHumanColor;

        public bool useFactionColor = false;
        public bool autoApplyFavColor = true;
        public bool autoApplyBold = true;

        public bool enableSelfTalkColor = true;
        public bool selfTalkItalic = false;
        public bool selfTalkBold = false;
        public Color selfTalkColor = DefaultSelfTalkColor;

        public bool enableKaomojiColoring = true;
        public bool kaomojiBold = false;
        public Color kaomojiColor = DefaultKaomojiColor;

        public bool enableRainbowEffect = true;
        public bool enableBlackWhiteEffect = true;

        // v1.2.12: coexistence with other dialogue colorizers (e.g. RimTalk-显示优化). When ON and the
        // speaker has no speech effect, dialogue text that already contains OUR-well-formed foreign
        // rich tags is kept as-is (only broken remnants sanitized) instead of being stripped and
        // re-colored by our keyword rules. Default OFF = the old always-normalize behaviour.
        public bool respectForeignRichText = false;

        // v1.2.08: perf diagnostics — logs [RTDC Perf] lines (KB/frame, GC counts, memo hit rates) every 5s.
        public bool debugGcMonitor = false;

        private Dictionary<string, StyleData> _combinedCache;
        private Regex _cachedRegexPattern;
        private float _lastRebuildTime = float.MinValue;
        private const float RebuildThrottleInterval = 1f;

        public void RebuildCacheThrottled()
        {
            float now = Time.realtimeSinceStartup;
            if (now - _lastRebuildTime >= RebuildThrottleInterval)
            {
                _lastRebuildTime = now;
                RebuildCache();
            }
        }

        public bool IsManualNameEntry(string name) { if (nameEntries == null) return false; for (int i = 0; i < nameEntries.Count; i++) { if (nameEntries[i].text == name) return true; } return false; }
        public Dictionary<string, StyleData> GetCombinedCache() { if (_combinedCache == null) RebuildCache(); return _combinedCache; }
        public Regex GetCachedRegex() { if (_combinedCache == null) RebuildCache(); return _cachedRegexPattern; }

        public void RebuildCache()
        {
            DynamicColorMod.ClearCaches();
            _combinedCache = new Dictionary<string, StyleData>();

            if (nameEntries != null)
            {
                foreach (var entry in nameEntries)
                {
                    if (entry == null || string.IsNullOrEmpty(entry.text)) continue;
                    _combinedCache[entry.text] = new StyleData(entry.color, entry.isBold);
                }
            }
            else { nameEntries = new List<ColorEntry>(); }

            if (Current.ProgramState == ProgramState.Playing && Current.Game != null && Current.Game.Maps != null)
            {
                try
                {
                    List<Pawn> allPawns = new List<Pawn>();
                    foreach (var map in Current.Game.Maps)
                    {
                        allPawns.AddRange(map.mapPawns.AllPawnsSpawned.Where(p =>
                            p.RaceProps.Humanlike || (enableForNonHumans && (p.RaceProps.Animal || p.RaceProps.IsMechanoid))
                        ));
                    }

                    foreach (var p in allPawns)
                    {
                        if (p == null || p.Name == null) continue;
                        string pName = p.Name.ToStringShort;
                        if (string.IsNullOrEmpty(pName)) continue;
                        if (_combinedCache.ContainsKey(pName)) continue;

                        bool allow = false;
                        if (p.RaceProps.Humanlike)
                        {
                            if (p.IsPrisoner) allow = enableForPrisoners;
                            else if (p.IsSlave) allow = enableForSlaves;
                            else if (p.HostileTo(Faction.OfPlayer)) allow = enableForEnemies;
                            else if (p.Faction != null && !p.Faction.IsPlayer) allow = enableForFriendlies;
                            else if (p.Faction == null) allow = enableForGuests;
                            else allow = true;
                        }
                        else { allow = enableForNonHumans; }

                        if (!allow) continue;

                        Color? finalColor = null;
                        bool finalBold = false;

                        if (p.RaceProps.Humanlike && autoApplyFavColor && p.story != null && p.story.favoriteColor != null)
                        {
                            finalColor = p.story.favoriteColor.color;
                            finalBold = autoApplyBold;
                        }
                        else if (useFactionColor && p.Faction != null)
                        {
                            finalColor = p.Faction.Color;
                            finalBold = false;
                        }
                        else if (!p.RaceProps.Humanlike && enableForNonHumans)
                        {
                            finalColor = nonHumanDefaultColor;
                            finalBold = false;
                        }

                        if (finalColor.HasValue) _combinedCache[pName] = new StyleData(finalColor.Value, finalBold);
                    }
                }
                catch (Exception) { }
            }

            if (keywordEntries != null)
            {
                foreach (var entry in keywordEntries)
                {
                    if (entry == null || string.IsNullOrEmpty(entry.text)) continue;
                    _combinedCache[entry.text] = new StyleData(entry.color, entry.isBold);
                }
            }
            else { keywordEntries = new List<ColorEntry>(); }

            if (_combinedCache.Count > 0)
            {
                var sortedKeys = _combinedCache.Keys.OrderByDescending(k => k.Length).Select(Regex.Escape);
                string pattern = "(" + string.Join("|", sortedKeys) + ")";
                try { _cachedRegexPattern = new Regex(pattern, RegexOptions.Compiled); } catch { _cachedRegexPattern = null; }
            }
            else { _cachedRegexPattern = null; }
        }

        public override void ExposeData()
        {
            Scribe_Collections.Look(ref nameEntries, "nameEntries", LookMode.Deep);
            Scribe_Collections.Look(ref keywordEntries, "keywordEntries", LookMode.Deep);
            Scribe_Collections.Look(ref bracketStyleEntries, "bracketStyleEntries", LookMode.Deep);
            if (nameEntries == null) nameEntries = new List<ColorEntry>();
            if (keywordEntries == null) keywordEntries = new List<ColorEntry>();
            if (bracketStyleEntries == null) bracketStyleEntries = new List<BracketStyleEntry>();

            Scribe_Values.Look(ref isGlobalEnabled, "isGlobalEnabled", true);
            Scribe_Values.Look(ref showHistoryTab, "showHistoryTab", true);
            Scribe_Values.Look(ref showAvatarInHistory, "showAvatarInHistory", true); // 保存头像开关
            Scribe_Values.Look(ref hangIndentHistory, "hangIndentHistory", true);
            Scribe_Values.Look(ref hangIndentOverlay, "hangIndentOverlay", true);
            Scribe_Values.Look(ref showDirectionalArrow, "showDirectionalArrow", true);
            Scribe_Values.Look(ref showDirectionalArrowInHistory, "showDirectionalArrowInHistory", true);
            Scribe_Values.Look(ref showDirectionalArrowVertical, "showDirectionalArrowVertical", false);
            Scribe_Values.Look(ref enableRelationEffects, "enableRelationEffects", true);
            Scribe_Values.Look(ref enableRimTalkNameColoring, "enableRimTalkNameColoring", true);
            Scribe_Values.Look(ref enableChatColoring, "enableChatColoring", true);
            Scribe_Values.Look(ref enableKeywordColoring, "enableKeywordColoring", true);
            Scribe_Values.Look(ref enableBubblesSync, "enableBubblesSync", true);
            Scribe_Values.Look(ref enableNativeBubbleSupport, "enableNativeBubbleSupport", true);
            Scribe_Values.Look(ref autoExportHistory, "autoExportHistory", false);
            Scribe_Values.Look(ref customExportPath, "customExportPath", "");
            Scribe_Values.Look(ref historyWindowOpacity, "historyWindowOpacity", 0.9f);

            Scribe_Values.Look(ref enableForPrisoners, "enableForPrisoners", true);
            Scribe_Values.Look(ref enableForSlaves, "enableForSlaves", true);
            Scribe_Values.Look(ref enableForGuests, "enableForGuests", true);
            Scribe_Values.Look(ref enableForFriendlies, "enableForFriendlies", true);
            Scribe_Values.Look(ref enableForEnemies, "enableForEnemies", true);
            Scribe_Values.Look(ref enableForNonHumans, "enableForNonHumans", false);
            Scribe_Values.Look(ref nonHumanDefaultColor, "nonHumanDefaultColor", DefaultNonHumanColor);

            Scribe_Values.Look(ref useFactionColor, "useFactionColor", false);
            Scribe_Values.Look(ref autoApplyFavColor, "autoApplyFavColor", true);
            Scribe_Values.Look(ref autoApplyBold, "autoApplyBold", true);

            Scribe_Values.Look(ref enableSelfTalkColor, "enableSelfTalkColor", true);
            Scribe_Values.Look(ref selfTalkItalic, "selfTalkItalic", false);
            Scribe_Values.Look(ref selfTalkBold, "selfTalkBold", false);
            Scribe_Values.Look(ref selfTalkColor, "selfTalkColor", DefaultSelfTalkColor);

            Scribe_Values.Look(ref enableKaomojiColoring, "enableKaomojiColoring", true);
            Scribe_Values.Look(ref kaomojiBold, "kaomojiBold", false);
            Scribe_Values.Look(ref kaomojiColor, "kaomojiColor", DefaultKaomojiColor);

            Scribe_Values.Look(ref enableRainbowEffect, "enableRainbowEffect", true);
            Scribe_Values.Look(ref enableBlackWhiteEffect, "enableBlackWhiteEffect", true);
            Scribe_Values.Look(ref debugGcMonitor, "debugGcMonitor", false);
            Scribe_Values.Look(ref respectForeignRichText, "respectForeignRichText", false);

            if (Scribe.mode == LoadSaveMode.PostLoadInit) RebuildCache();
        }
    }

    // ==========================================
    // 3. Mod 主类
    // ==========================================
    public class DynamicColorMod : Mod
    {
        public static DynamicColorSettings settings;
        public static Pawn CurrentProcessingPawn = null;
        public static Pawn CurrentRecipientPawn = null;
        public static Harmony harmony;
        public static string VersionString = "1.2.12";

        // ===== 版本事件记录 (仅源码记录，不参与编译/部署/git) =====
        // 2026-12-25: v1.2.12 开发（实测三问题修复）
        //   1) 修气泡全白回归：v1.2.11 气泡状态机里 RawRef命中与未见文本两个分支
        //      都存在"eff==0 只记录不渲染"的死路 → 无特效小人的气泡永不keyword
        //      着色（v1.2.10 及以前首见即渲染所以正常）。现两分支无条件 render，
        //      eff=0 走完整 keyword 着色并记录 ColoredRef 实现稳态跳过
        //   2) 修悬浮窗黑白失效：特效改由行内解析的 speaker 直接计算 effColor 并
        //      直调 GenerateRainbowText/GenerateBlackWhiteText，不再依赖
        //      CurrentProcessingPawn 静态链（诊断显示 bwoverlay 只命中一次，静态
        //      链路在帧间不可靠）；无特效行照旧走 memo 管线，P1/P2 性能成果保留
        //   3) 诊断日志全面降级为 Log.Message 白字（DiagOnce/DiagThrottled），
        //      不再用红色 Log.Error 吓玩家；新增 ovleff（悬浮窗特效判定，60s节流）
        //      与 style 类别日志（style:/styleSup:/styleProv，每 pawn一次性）
        //   4) conflictingTraits 位置修正与特质description风格保底随 26deb46
        //      先行发布（无版本号）
        //
        // 2026-12-25: v1.2.11 开发（黑白波浪动画 + 杀马特/葬爱家族彩蛋特质 + AI风格注入）
        //   1) 黑白特效动画化(方案B)：保留粗体交替结构，明度按字符相位做行进波
        //      (sin, 饱和度0只动明度, 0x66~0xFF 灰度)，波浪从句首滚向句尾；200ms节流
        //      内部缓存(_bwCache)+256级灰度hex查表，稳态零分配，分配量约为彩虹1/4
        //   2) 悬浮窗短路门控: p2Effect!=1 → p2Effect==0，黑白与彩虹同为动画类
        //   3) 气泡状态机重写: BubbleColorState{RawRef,ColoredRef,EffectKind}，
        //      彩虹/黑白气泡每帧从RawRef重渲染(内部节流兜底,引用比对免写)；特效结束
        //      写回原文(修复清凉茶洗不掉气泡颜色)；外来富文本气泡锁定不碰
        //   4) 新增特质(Defs): RTDC_Shamate 杀马特(社交+2/智力-2, 自动彩虹特效,
        //      火星文说话) / RTDC_Zangai 葬爱家族(艺术+2/精神崩溃阈值+0.02,
        //      自动黑白波浪特效, 葬爱风说话)；commonality 0.4 稀有彩蛋，互斥
        //   5) GetSpeechEffectKind 扩展: 药物hediff → 清语静心抑制 → 特质特效;
        //      RimTalk_SpeechCalm hediff(180000tick=3天)由环缘水授予，抑制特质
        //      特效与风格注入，到期复发可再喝
        //   6) AI风格注入: RimTalkPromptAPI.InjectPawnSection 反射调用(锚 Traits
        //      类目 After)，provider 按 pawn 特质返回火星文/葬爱风格指令，普通
        //      pawn 返回 null 自动跳过；注册表被清时每60秒自愈重注册
        //
        // 2026-12-25: v1.2.10
        //   1) 修悬浮窗着色丢失说话人上下文的回归：RimTalk v1.2.14 拆掉
        //      BuildFinalRichText 钩子后，悬浮窗改由本模组自调 ColorizeStringCached，
        //      但该调用点没设 CurrentProcessingPawn（主循环里明明有 speaker 变量），
        //      hediff 特效判定拿不到 pawn → 彩虹/黑白永远不走。记录窗
        //      (RecordToSessionHistory)、气泡 (Patch_Bubbles)、参与者横排
        //      (DrawParticipants) 都显式设过 pawn，只有悬浮窗这条路径漏了
        //   2) 修 v1.2.08 memo 的连带伤害：_colorizeMemo 只按文本做 key，特效文本
        //      一旦入缓存 → 同文本不同 pawn 互相串结果、彩虹动画被定格。现在
        //      ColorizeStringCached 对特效文本旁路 memo（彩虹直接 GenerateRainbowText，
        //      内部 0.05s 时间缓存；黑白走 ColorizeString 的 hediff 分支，不进 memo）
        //   3) RowState 新增 LastEffect 分量：特效状态在整行指纹之外。无特效行照旧
        //      整行短路；拿到/失去黑白状态下一帧重算生效；彩虹行(==1)永远不短路，
        //      保证动画流动。GetSpeechEffectKind 每行每帧一次 hediff 扫描，开销可忽略
        //   4) ColorizeMemo 记录 EffectKind，行级短路同样按特效状态失效
        //
        // 2026-11-03: v1.2.09 开发（P2 性能收尾——稳态帧整行短路）
        //   1) RowState 整行指纹短路: (PawnName/Dialogue 字段引用, speaker, 设置标志打包,
        //      字号, 行宽, 2秒时间桶)全部一致 → 整行跳过(拼串/测宽/测高/匹配/发布全免),
        //      仅复用缓存的 FrameDirections 条目。时间桶保证关系/好感/最爱色等慢变输入
        //      周期性重算；设置切换/外部写入自动失效(字段引用变化)
        //   2) FrameDirections 条目对象复用(原每行每帧 new OverlayDirectionInfo)
        //   3) 历史窗口 HistRowState: "[A -> B]"/"[A]" 显示串+测量+彩色标签按
        //      (名字/收件人/badge/dim状态)缓存; 收件人颜色一并进缓存
        //   4) DrawParticipants 竖排 line1/line2 与横排目标彩签单槽 memo
        //   5) 气泡着色引用短路(替代每帧 Contains 标签扫描)
        //   6) 修启动日志 RimTalk 探测(CachedMessageLine 是嵌套类型, 用 GetNestedType)
        //   [RTDC Perf] 新增"整行"命中率指标
        //
        // 2026-11-03: v1.2.08 开发（玩家反馈：开启本模组后每帧内存分配 ~150KB/帧，约 2 秒一次 GC 卡顿）
        //   性能优化第一阶段 P1（纯 memo/缓存，行为不变）:
        //   根因: 每帧无条件重算静态画面——断行二分(每行2次×8步Substring/CalcSize)、剥tag正则
        //     重复跑、拼好的彩串每帧重建再比较、反射Invoke每帧分配参数数组、new GUIContent等
        //   修复:
        //     1) StripTagsCached: 按字符串引用键控的 CWT memo，覆盖所有热点剥tag点
        //     2) SplitRichTextFirstLine memo: (文本引用,宽度,字号)键控，稳态帧二分完全消失
        //     3) 对话着色前置短路: 每行记住上次写入串，ReferenceEquals命中跳过剥取/清理/重着色
        //     4) 匹配 memo: 每行缓存 SessionHistory 匹配结果，文本引用失效才 4-pass 重扫
        //     5) GetOverlayFontSize/ShowGroupColors 帧缓存(照抄 GetRimTalkPlayerName 模式)
        //     6) 常量符号宽度缓存([ ] -> 于字号) + 共享 GUIContent + hex ToHtmlStringRGB memo
        //     7) _colorizeMemo 改 LRU 淘汰(原"满96全清"会周期性丢失全部命中)
        //     8) _nameToPawnCache 失效修复: 换图/每60s清空(修 pawn 死亡/重命名后返回旧引用)
        //     9) 诊断: GC监控开关(默认关,每5s一行[RTDC Perf]) + LogThrottle.ErrorOnce + 启动状态日志
        //   保留 Interaction Bubbles 检测(仅启动时跑一次,零每帧开销; IB玩家仍需要兼容路径)
        //
        // 2026-09-04: v1.2.03 成功上传 Steam 创意工坊
        //   事件: 修复横向 [A->B] 在 RimTalk 关闭"显示目标名称"时箭头消失/目标名不可点击
        //
        // 2026-10-31: v1.2.07 开发（玩家反馈：粗体目标名被对话文字叠压）
        //   现象: 玩家截图显示 B（目标名）为彩色粗体且被对话文字压住；A、B 名字越长越明显；
        //         玩家在设置里开关若干功能后暂时恢复正常
        //   根因（缺陷 C）: Verse.Text.CalcSize 会 StripTags() 并按常规字重测量，而名字带 <b>
        //     标签以粗体渲染——粗体字宽更大，NameWidth 系统性偏小，而 RimTalk 把对话起点固定
        //     在 NameWidth+5 → 粗体名字尾巴被对话文字压住（误差随字数增长）
        //   修复:
        //     1) 新增 MeasureTextWidth(text, bold)：临时 CurFontStyle.fontStyle = Bold 测量、
        //        finally 还原；同步处与自绘处统一使用；段宽安全余量统一 2px
        //     2) 缺陷 A: 宽度同步移出 enableRimTalkNameColoring（染色关闭仍画箭头时必须加宽）
        //     3) 缺陷 B: 独白/未匹配行 NameWidth 加 "[" + 完整名字 + "]" 下限
        //     4) 缺陷 D: 字符串嗅探守卫（PawnName 含标签即跳过）改为仅 LEGACY 模式生效——
        //        此前任何外部写入标签的 PawnName 会让该行永久跳过宽度同步，直到 RimTalk
        //        重建缓存（这正是"开关一下就好"的机制）
        //
        // 2026-10-25: v1.2.06 开发（玩家反馈 "0555FFF" 泄漏 + 粗体遗漏）
        //   1) 修复: 玩家报告"有bug显示0555FFF"——根因双源:
        //      a) AI 模型偶尔在回复中回显残缺富文本标签（如 "<color=#0555FF" 无 '>' 收尾）
        //      b) RimTalk v1.4.4 SpeechBubble.PreWrapText 逐字符断行且完全无视标签，会在标签
        //         中间插入换行，Unity 解析失败后把十六进制码当明文渲染出来
        //      修复: 新增 SanitizeBrokenTags()（清残缺标签/孤立hex碎片/畸形color标签）+
        //      Harmony Prefix SpeechBubble.ComputeDimensions(float)（断行前先剥离 Text 里全部
        //      标签，让 PreWrapText 永远处理纯文本；我们的染色在 WrappedText 上、不受影响）
        //      + overlay 染色入口二次清洗。双版本安全: 工坊 RimTalk 1.6/1.7 同 DLL，
        //      ComputeDimensions(Single) 签名两版本一致（已反编译核实）
        //   2) 修复: 名字粗体勾选后 overlay 里说话者 A 不加粗（目标 B 正常）——
        //      isSpeakerBold 取出后未使用；三处 SpeakerLabel/PawnName 写入点全部补上 <b> 包裹
        //
        // 2026-10-23: v1.2.05 开发（玩家反馈回归修复）
        //   现象: 玩家反馈"更新后 overlay 里 [A -> B] 箭头永久开启；设置里关闭后文字与箭头重叠，
        //         开关一次暂时恢复，但新对话出现后复发。记录窗正常，仅 overlay 异常"
        //   根因: v1.2.04 重构引入回归——
        //     1) FrameDirections 发布块无条件写入接收者信息（不看 showDirectionalArrow 开关）
        //     2) DrawParticipants 消费方查到映射即画 [A -> B]；showDirectionalArrow 只决定横/竖排
        //        （关=横排画箭头，开=可能竖排——横竖都画！）
        //     而箭头关闭时名字染色分支按 [A] 宽度预留 NameWidth → 自绘的箭头+目标名超出
        //     NameWidth → RimTalk 对话文本矩形压在箭头上 → 重叠
        //   修复: 发布方+消费方双端都检查 showDirectionalArrow；关闭时 dir=null 走独白自绘路径
        //     （彩色 [A] + WordWrap 修复保留），NameWidth 与实际绘制内容重新一致
        //
        // 2026-10-23: v1.2.04（适配 RimTalk v1.4.4）
        //   1) 修复: RimTalk v1.4.4 移除 overlay 缓存的 TargetLabel/DirectionWidth/TargetWidth/TargetName
        //      （UpdateAndRecalculateCache 无条件置空，DrawParticipants 只画 [A]），导致指向箭头
        //      [A -> B] 全部消失。改为 FrameDirections 每帧映射 + 我们自己绘制 [A -> B]
        //      （数据源: SessionHistory 一手记录，RawDialogue 四级匹配已验证）
        //   2) 修复: 名字列宽度测量错配（缓存构建时字体 vs 渲染字体不一致 + 旧宽度残留）
        //      导致"艾莉/维斯卡被截断折叠到下一行、只剩一个字"。改为绘制前无条件净文本重测
        //   3) 修复: 模组设置页底部"数据管理/自定义名字"区段被裁掉（viewRect 固定 1350f
        //      + Listing 自动换列把区段移出视野）。改为动态累计内容高度 + maxOneColumn
        //   4) 修复: CJK 名字在精确贴合矩形下被 wordWrap 折行（"[慕尼" / "]"换行 / 名字末字掉行）。
        //      自绘段统一 Text.WordWrap=false + 段宽安全余量；独白行接管自绘
        //   5) 移除 [RTDC DIAG] 临时诊断日志
        //
        // 2026-09-17: [决策记录] 经评估，决定不新增 AI 内容识别（维持现状）
        //   背景: 玩家反馈的三个边缘问题——
        //     1) 单字名误染（如访客叫"的"，全文"的"字都被染色）
        //     2) 无括号表情无法染色（如 ＼(^o^)／、>_< 等括号外/无括号形态）
        //     3) 指向性对话偶尔不够准（依赖"上一行说话者"猜测兜底）
        //   决策理由:
        //     - RimTalk 10 天内 v1.2.6→v1.2.14，内部 API 频繁变动（BuildFinalRichText 被移除即是一例），
        //       此时再反射其 API 配置做 AI 辅助会持续产生兼容负担
        //     - AI 识别需消耗玩家自己的 token/增加延迟/新增失败模式，与本模组
        //       "无额外 AI 开销的染色增强"定位相悖
        //   未来可选的轻量方案清单（仅当多名玩家反复反馈且本地方案确实不足时再考虑）:
        //     a) 单字/高频名只在称呼位染色（本地确定性，几十行代码；手动添加的名字条目保持全文染色）
        //     b) 无括号表情扫描器（复用 IsLikelyKaomoji 的强符号表，扫描括号外表情簇，长度≤12、
        //        以 CJK/标点为边界；另可在工坊简介建议玩家在 RimTalk 指令中加
        //        "颜文字一律用全角括号包裹"，零代码缓解）
        //     c) 自行解析 ApiLog.Response 的原始 JSONL（每轮 name/target/act），
        //        使指向性对话与 AI 判定完全对齐（确定性、零成本），替代"上一行猜测"兜底
        //     d) AI 辅助仅作最后兜底且默认关闭（反射 RimTalk 配置、仅 OpenAI 兼容系+Gemini、
        //        结果按文本缓存、失败静默回落本地规则）——需等 RimTalk API 稳定后再评估
        // ==============================================================

        public static bool IsDrawingBubble = false;
        public static bool IsDrawingChatLog = false;
        public static int lastBubbleFrame = -1;
        public static int lastChatLogFrame = -1;

        public const string RainbowHediffDefName = "RimTalk_RainbowStatus";
        public const string BlackWhiteHediffDefName = "RimTalk_BlackWhiteStatus";
        public static bool hasBubblesMod = false;

        private Vector2 mainScrollPosition = Vector2.zero;
        private float _settingsContentHeight = 1350f;
        public static Vector2 logViewerScrollPos = Vector2.zero;

        private Vector2 nameListScrollPos = Vector2.zero;
        private Vector2 keywordListScrollPos = Vector2.zero;

        private string inputNameBuffer = "";
        private string inputKeywordBuffer = "";
        private string inputOpenSymbolBuffer = "";
        private string inputCloseSymbolBuffer = "";
        private Vector2 bracketListScrollPos = Vector2.zero;

        public static List<LogItem> SessionHistory = new List<LogItem>();
        public static HashSet<object> RecordedObjects = new HashSet<object>();
        public static HashSet<Guid> RecordedTalkIds = new HashSet<Guid>();
        public const int MaxHistoryCount = 200;

        public static List<FieldInfo> BubblePawnFields = new List<FieldInfo>();
        private static Dictionary<string, Pawn> _nameToPawnCache = new Dictionary<string, Pawn>();

        internal static readonly Regex RichTagRegex = new Regex("<.*?>", RegexOptions.Compiled);

        // ===== v1.2.08 P1 性能基建 =====
        // 剥 tag 是热路径里最高频的分配源（每行每帧 3-6 处 RichTagRegex.Replace）。按字符串"引用"
        // 键控的 CWT memo：RimTalk 缓存行字段里的串是同一实例反复读出（未变即同引用），命中即
        // 零分配零正则。串被替换写字段后引用变化 → 自动 miss → 重算。CWT 弱引用随宿主回收。
        private static System.Runtime.CompilerServices.ConditionalWeakTable<string, StripTagEntry> _stripTagCwt =
            new System.Runtime.CompilerServices.ConditionalWeakTable<string, StripTagEntry>();
        private class StripTagEntry { public string stripped; public string trimmed; }
        private static StripTagEntry GetStripEntry(string s)
        {
            StripTagEntry e;
            bool hit = _stripTagCwt.TryGetValue(s, out e);
            if (settings != null && settings.debugGcMonitor) PerfCounter_Strip(hit);
            if (!hit)
            {
                string raw = RichTagRegex.Replace(s, "");
                e = new StripTagEntry { stripped = raw, trimmed = raw.Trim() };
                _stripTagCwt.Add(s, e);
            }
            return e;
        }
        /// <summary>StripTags with reference-keyed memo (hot path). Use for repeated strips of the same instance.</summary>
        public static string StripTagsCached(string s)
        {
            if (string.IsNullOrEmpty(s)) return s ?? "";
            if (s.IndexOf('<') < 0) return s; // fast path: nothing to strip, no memo entry
            return GetStripEntry(s).stripped;
        }
        /// <summary>StripTags+Trim with reference-keyed memo (hot path).</summary>
        public static string StripTagsTrimmedCached(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            if (s.IndexOf('<') < 0) return s.Trim(); // Trim can still allocate on mismatch; acceptable (rare path)
            return GetStripEntry(s).trimmed;
        }

        // Shared GUIContent: MeasureTextWidth/CalcHeight wrappers used to 'new GUIContent' per call.
        private static readonly GUIContent _sharedGuiContent = new GUIContent();

        // Constant symbol widths keyed by font size (re-measured only when OverlayFontSize changes).
        private static float _cachedBracketFontSize = -1f;
        private static float _cachedWLeftBracket, _cachedWRightBracket, _cachedWArrowSpaced, _cachedWArrowPlain;
        internal static void RefreshSymbolWidths(float fontSize)
        {
            if (Mathf.Approximately(_cachedBracketFontSize, fontSize)) return;
            _cachedBracketFontSize = fontSize;
            _cachedWLeftBracket = Text.CalcSize("[").x;
            _cachedWRightBracket = Text.CalcSize("]").x;
            _cachedWArrowSpaced = Text.CalcSize(" -> ").x;
            _cachedWArrowPlain = Text.CalcSize("->").x;
        }
        public static float WLeftBracket { get { RefreshSymbolWidths(Text.fontStyles[(int)GameFont.Small].fontSize); return _cachedWLeftBracket; } }
        public static float WRightBracket { get { RefreshSymbolWidths(Text.fontStyles[(int)GameFont.Small].fontSize); return _cachedWRightBracket; } }
        public static float WArrowSpaced { get { RefreshSymbolWidths(Text.fontStyles[(int)GameFont.Small].fontSize); return _cachedWArrowSpaced; } }
        public static float WArrowPlain { get { RefreshSymbolWidths(Text.fontStyles[(int)GameFont.Small].fontSize); return _cachedWArrowPlain; } }

        // hex string memo: ToHtmlStringRGB allocates a new string every call; colors repeat heavily.
        private static readonly Dictionary<Color32, string> _hexMemo = new Dictionary<Color32, string>();
        public static string ToHtmlRgbCached(Color c)
        {
            string v;
            var key = (Color32)c;
            if (!_hexMemo.TryGetValue(key, out v))
            {
                if (_hexMemo.Count > 256) _hexMemo.Clear();
                v = ColorUtility.ToHtmlStringRGB(c);
                _hexMemo[key] = v;
            }
            return v;
        }

        // ===== v1.2.08 诊断: 节流错误日志 + GC 监控 =====
        private static readonly HashSet<string> _loggedOnceKeys = new HashSet<string>();
        public static void ErrorOnce(string key, string message)
        {
            if (_loggedOnceKeys.Add(key)) Log.Error("[RimTalk DynamicColors] " + message);
        }

        // v1.2.12: soft diagnostics — same once/throttle semantics but Log.Message (white).
        // Players mistook the red ErrorOnce lines for crashes; these are informational only.
        public static void DiagOnce(string key, string message)
        {
            if (_loggedOnceKeys.Add(key)) Log.Message("[RTDC 状态] " + message);
        }
        private static readonly Dictionary<string, float> _diagThrottle = new Dictionary<string, float>();
        public static void DiagThrottled(string key, float seconds, string message)
        {
            float diagNow = Time.realtimeSinceStartup;
            if (_diagThrottle.TryGetValue(key, out float last) && diagNow - last < seconds) return;
            _diagThrottle[key] = diagNow;
            Log.Message("[RTDC 诊断] " + message);
        }

        // GC monitor: default OFF. When ON, logs one [RTDC Perf] line every 5s of game time.
        private static long _perfBytesSnapshot = 0;
        private static int _perfFramesSnapshot = 0;
        private static int _perfGc0Prev, _perfGc1Prev, _perfGc2Prev;
        private static float _perfNextLogTime = -1f;
        private static int _perfSplitQueries, _perfSplitHits, _perfStripQueries, _perfStripHits, _perfMatchQueries, _perfMatchHits, _perfRowQueries, _perfRowHits;
        internal static void PerfCounters_ResetTick() { } // placeholder (kept for clarity)
        public static void PerfCounter_Split(bool hit) { _perfSplitQueries++; if (hit) _perfSplitHits++; }
        public static void PerfCounter_Strip(bool hit) { _perfStripQueries++; if (hit) _perfStripHits++; }
        public static void PerfCounter_Match(bool hit) { _perfMatchQueries++; if (hit) _perfMatchHits++; }
        public static void PerfCounter_Row(bool hit) { _perfRowQueries++; if (hit) _perfRowHits++; }
        public static void PerfMonitor_Tick()
        {
            if (settings == null || !settings.debugGcMonitor) return;
            float now = Time.unscaledTime;
            if (_perfNextLogTime < 0f) { _perfNextLogTime = now + 5f; _perfBytesSnapshot = GC.GetTotalMemory(false); _perfFramesSnapshot = Time.frameCount; _perfGc0Prev = GC.CollectionCount(0); _perfGc1Prev = GC.CollectionCount(1); _perfGc2Prev = GC.CollectionCount(2); return; }
            if (now < _perfNextLogTime) return;
            long bytesNow = GC.GetTotalMemory(false);
            int framesNow = Time.frameCount;
            int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
            int frames = Mathf.Max(1, framesNow - _perfFramesSnapshot);
            float kbPerFrame = (bytesNow - _perfBytesSnapshot) / 1024f / frames;
            string split = _perfSplitQueries > 0 ? (_perfSplitHits * 100 / _perfSplitQueries).ToString() + "%" : "n/a";
            string strip = _perfStripQueries > 0 ? (_perfStripHits * 100 / _perfStripQueries).ToString() + "%" : "n/a";
            string match = _perfMatchQueries > 0 ? (_perfMatchHits * 100 / _perfMatchQueries).ToString() + "%" : "n/a";
            string row = _perfRowQueries > 0 ? (_perfRowHits * 100 / _perfRowQueries).ToString() + "%" : "n/a";
            Log.Message($"[RTDC Perf] {frames}帧 | 分配 {kbPerFrame:F1} KB/帧 | GC(0/1/2) {g0 - _perfGc0Prev}/{g1 - _perfGc1Prev}/{g2 - _perfGc2Prev} | memo命中 断行{split} 剥tag{strip} 匹配{match} 整行{row}");
            _perfBytesSnapshot = bytesNow; _perfFramesSnapshot = framesNow;
            _perfGc0Prev = g0; _perfGc1Prev = g1; _perfGc2Prev = g2;
            _perfSplitQueries = 0; _perfSplitHits = 0; _perfStripQueries = 0; _perfStripHits = 0; _perfMatchQueries = 0; _perfMatchHits = 0; _perfRowQueries = 0; _perfRowHits = 0;
        }


        // ===== v1.2.07: BOLD-AWARE NAME WIDTH MEASUREMENT =====
        // Root cause of "dialogue text presses onto the bold name" (player report with screenshot):
        // Verse.Text.CalcSize does text.StripTags() and measures at the CURRENT font style's weight,
        // so a name we render with a <b> tag measures as the REGULAR weight while it RENDERS bold.
        // Bold glyphs are wider -> NameWidth ends up too small -> RimTalk's dialogue rect (which
        // starts at NameWidth + 5) lands on the bold target name tail. The error grows with name
        // length, exactly matching "more obvious when A/B names are long".
        // Fix: measure with the SAME style instance the renderer uses, temporarily switched to
        // FontStyle.Bold (this is the same pattern RimTalk itself uses for fontSize juggling).
        public static float MeasureTextWidth(string text, bool bold)
        {
            if (string.IsNullOrEmpty(text)) return 0f;
            if (!bold) return Text.CalcSize(text).x;
            GUIStyle style = null;
            FontStyle prevStyle = FontStyle.Normal;
            try
            {
                style = Text.CurFontStyle;
                prevStyle = style.fontStyle;
                style.fontStyle = FontStyle.Bold;
                _sharedGuiContent.text = text;
                return style.CalcSize(_sharedGuiContent).x;
            }
            catch
            {
                return Text.CalcSize(text).x;
            }
            finally
            {
                if (style != null) style.fontStyle = prevStyle;
            }
        }

        // Width of "[", "]" and " -> " with the same safety pad we give every segment.
        public const float SegmentSafetyPad = 2f;

        // v1.2.08: shared-GUIContent CalcHeight (was 'new GUIContent' per call in the hot loop).
        public static float CalcHeightShared(string text, float width)
        {
            _sharedGuiContent.text = text;
            return Text.CurFontStyle.CalcHeight(_sharedGuiContent, width);
        }

        // v1.2.06: AI models sometimes echo partial/broken rich-text tags into their reply (e.g.
        // "<color=#0555FF" with no '>', or a lone "0555FFF>" fragment). RimTalk's bubble wrapper
        // (SpeechBubble.PreWrapText) measures char-by-char and is TAG-BLIND, so it can also split a
        // tag in half; Unity then fails to parse the tag and renders its hex as visible text
        // (player report: "有bug显示0555FFF"). These regexes clean every broken shape.
        internal static readonly Regex UnclosedTagRegex = new Regex("<[a-zA-Z/][^>]*$", RegexOptions.Compiled);          // dangling "<color=#0555FF" at end (no '>')
        internal static readonly Regex OrphanCloseRegex = new Regex("(?:^|[^<0-9A-Fa-f])?>?(?:[0-9A-Fa-f]{4,12})?>", RegexOptions.Compiled); // lone "0555FFF>" without '<'
        internal static readonly Regex MalformedColorHexRegex = new Regex("</?color\\s*=\\s*#?[0-9A-Fa-f]{0,5}(?![0-9A-Fa-f])[^>]*>", RegexOptions.Compiled); // <color=#0555F> (5 hex)
        internal static readonly Regex HexRunRegex = new Regex("(?<![0-9A-Fa-f<])[0-9A-Fa-f]{6,8}(?![0-9A-Fa-f])", RegexOptions.Compiled); // bare 6-8 hex run (inside<> handled above)

        /// <summary>
        /// v1.2.06: strip AI-echoed/broken rich-text garbage that would leak as visible "0555FFF"-style text.
        /// Only removes BROKEN tags and bare hex runs; well-formed tags (&lt;color=#AABBCC&gt;, &lt;b&gt;...) are kept.
        /// </summary>
        public static string SanitizeBrokenTags(string input)
        {
            if (string.IsNullOrEmpty(input) || input.IndexOf('<') < 0 && !HasBareHexRun(input)) return input;
            string result = input;
            // 1) malformed color tags (hex length != 6/8): <color=#0555F>, <color=0555FFFA>, <color=#ZZZZZZ>
            result = MalformedColorHexRegex.Replace(result, "");
            // 2) dangling unclosed tag tail: "...<color=#0555FF" (no '>' anywhere after '<')
            result = UnclosedTagRegex.Replace(result, "");
            // 3) orphan closing fragment: "0555FFF>" with no opening '<' — turn into nothing (keep the '>' only if it ends a valid tag, which step 2/1 already ensured not)
            result = OrphanCloseRegex.Replace(result, m =>
            {
                // keep any captured non-hex prefix chars (like punctuation), drop the hex fragment + '>'
                string v = m.Value;
                int gt = v.IndexOf('>');
                return v.Length > gt + 1 ? v.Substring(gt + 1) : "";
            });
            // 4) bare 6-8 char hex runs NOT inside a tag (e.g. "leaked 0555FFF text") — these are
            //    what Unity already failed to parse; remove them so they can't render.
            result = HexRunRegex.Replace(result, "");
            return result;
        }

        private static bool HasBareHexRun(string s)
        {
            return HexRunRegex.IsMatch(s);
        }

        private static Dictionary<string, RainbowCacheEntry> _rainbowCache = new Dictionary<string, RainbowCacheEntry>();
        internal const float RainbowCacheUpdateInterval = 0.05f;

        private static List<float> _cachedRowHeights = new List<float>();
        private static List<float> _cachedRowYPositions = new List<float>();
        private static List<string> _cachedRowHangFirst = new List<string>();
        private static List<string> _cachedRowHangRest = new List<string>();

        // ===== v1.2.09 P2: history window per-row label cache =====
        // The visible-row loop rebuilds "[A -> B]" / "[A]" plain + rich labels and re-measures them
        // every frame. Keyed weakly by LogItem; invalidated by dim-mode/arrow settings flags.
        private class HistRowState
        {
            public string NameRef; public string RecipientRef; public string Badge;
            public int DimFlags; // 0 = normal, 1 = dimmed
            public string DisplayName;      // "[A -> B]" plain (for measuring)
            public string RichNoArrow;      // colored "[A]"
            public string RichArrow;        // colored "[A -> B]"
            public float NameWidth;
        }
        private static System.Runtime.CompilerServices.ConditionalWeakTable<LogItem, HistRowState> _histRowCwt =
            new System.Runtime.CompilerServices.ConditionalWeakTable<LogItem, HistRowState>();

        private static float _cachedTotalHeight = 0f;
        private static int _lastHistoryCount = -1;
        private static string _lastFilterName = "";
        private static float _lastViewWidth = 0f;
        private static bool _lastHangState = true;
        private static bool _lastDimMode = true;
        private static bool _lastAvatarState = true;
        private static bool _lastArrowState = true;

        public static string filterPawnName = "All";
        public static bool filterDimMode = true;

        public DynamicColorMod(ModContentPack content) : base(content)
        {
            settings = GetSettings<DynamicColorSettings>();
            if (settings == null) settings = new DynamicColorSettings();
            if (settings.nameEntries == null) settings.nameEntries = new List<ColorEntry>();
            if (settings.keywordEntries == null) settings.keywordEntries = new List<ColorEntry>();

            harmony = new Harmony("com.rimtalkdynamiccolors.ui");
            harmony.PatchAll();

            LongEventHandler.ExecuteWhenFinished(() => {
                TryPatchInteractionBubbles();
                TryPatchRimTalkSafe();
                LogStartupState();
            });
        }

        // v1.2.08: one-shot startup diagnostics — which RimTalk variant we adapted to, whether
        // Interaction Bubbles was patched, and the memo capacities. Runs once after mods load.
        private static void LogStartupState()
        {
            try
            {
                string rimtalkStyle = "未检测到 RimTalk";
                try
                {
                    // CachedMessageLine is a NESTED type: RimTalk.UI.Overlay.CachedMessageLine in metadata.
                    // Probe the SpeakerLabel field on the nested type (v1.2.08 first cut guessed a
                    // top-level namespace string and always logged LEGACY).
                    Type overlayType = AccessTools.TypeByName("RimTalk.UI.Overlay");
                    if (overlayType != null)
                    {
                        Type rowType = overlayType.GetNestedType("CachedMessageLine", BindingFlags.Public | BindingFlags.NonPublic);
                        rimtalkStyle = (rowType != null && AccessTools.Field(rowType, "SpeakerLabel") != null)
                            ? "RimTalk 新式缓存(SpeakerLabel, v1.4.4+适配)"
                            : "RimTalk 旧式缓存(LEGACY)";
                    }
                }
                catch { rimtalkStyle = "RimTalk 结构探测失败"; }
                Log.Message($"[RTDC] v{VersionString} 启动 | {rimtalkStyle} | InteractionBubbles: {(hasBubblesMod ? "已挂接" : "未安装")} | memo: colorize {ColorizeMemoCapacity} split 64 hex 256 strip CWT");
            }
            catch { }
        }

        private void TryPatchRimTalkSafe()
        {
            try
            {
                Type overlayType = AccessTools.TypeByName("RimTalk.UI.Overlay");
                if (overlayType != null)
                {
                    MethodInfo targetMethod = AccessTools.Method(overlayType, "DrawMessageLog");
                    if (targetMethod != null)
                    {
                        harmony.Patch(targetMethod,
                            prefix: new HarmonyMethod(typeof(Patch_DrawMessageLog_Manual), nameof(Patch_DrawMessageLog_Manual.Prefix)),
                            postfix: new HarmonyMethod(typeof(Patch_DrawMessageLog_Manual), nameof(Patch_DrawMessageLog_Manual.Postfix))
                        );
                    }

                    // Participant column takeover: whenever the mod is enabled and a two-participant
                    // [A -> B] line is shown, the Prefix fully owns the brackets/arrow so colors follow
                    // each pawn's own identity (visitor speaker -> cyan brackets) instead of white.
                    // Vertical stack layout is also handled inside (line1 [A], line2 -> [B]).
                    MethodInfo drawParticipantsMethod = AccessTools.Method(overlayType, "DrawParticipants");
                    if (drawParticipantsMethod != null)
                    {
                        harmony.Patch(drawParticipantsMethod,
                            prefix: new HarmonyMethod(typeof(Patch_RimTalkDrawParticipants), nameof(Patch_RimTalkDrawParticipants.Prefix))
                        );
                    }
                }

                Type talkServiceType = AccessTools.TypeByName("RimTalk.Service.TalkService");
                if (talkServiceType != null)
                {
                    MethodInfo createInteractionMethod = AccessTools.Method(talkServiceType, "CreateInteraction");
                    if (createInteractionMethod != null)
                    {
                        harmony.Patch(createInteractionMethod,
                            postfix: new HarmonyMethod(typeof(Patch_TalkService_CreateInteraction), nameof(Patch_TalkService_CreateInteraction.Postfix)));
                    }

                    // Consume-time recorder: closes the window where an overlay row is already visible
                    // (SpokenTick set in ConsumeTalk) but the turn has not been recorded yet.
                    MethodInfo consumeTalkMethod = AccessTools.Method(talkServiceType, "ConsumeTalk");
                    if (consumeTalkMethod != null)
                    {
                        harmony.Patch(consumeTalkMethod,
                            postfix: new HarmonyMethod(typeof(Patch_TalkService_ConsumeTalk), nameof(Patch_TalkService_ConsumeTalk.Postfix)));
                    }
                }

                Type customDialogueType = AccessTools.TypeByName("RimTalk.Service.CustomDialogueService");
                if (customDialogueType != null)
                {
                    // Player-typed messages flow through CustomDialogueService.ExecuteDialogue. RimTalk exposes
                    // SEVERAL overloads (e.g. the 4-arg forwarding wrapper and the 5-arg core method that accepts
                    // imageBase64). AccessTools.Method(type, name) without parameter types throws
                    // AmbiguousMatchException on overloads, silently killing the whole registration. Patch EVERY
                    // ExecuteDialogue overload instead so player messages are recorded regardless of which one runs.
                    var executeDialogueMethods = AccessTools.GetDeclaredMethods(customDialogueType)
                        .Where(m => m.Name == "ExecuteDialogue");
                    if (executeDialogueMethods.Any())
                    {
                        foreach (var executeDialogueMethod in executeDialogueMethods)
                        {
                            harmony.Patch(executeDialogueMethod,
                                postfix: new HarmonyMethod(typeof(Patch_CustomDialogueService_ExecuteDialogue), nameof(Patch_CustomDialogueService_ExecuteDialogue.Postfix)));
                        }
                    }
                    else
                    {
                        // Fallback: explicitly target the 5-arg core overload (Pawn, Pawn, string, bool, string).
                        MethodInfo executeDialogueCore = AccessTools.Method(customDialogueType, "ExecuteDialogue",
                            new Type[] { typeof(Pawn), typeof(Pawn), typeof(string), typeof(bool), typeof(string) });
                        if (executeDialogueCore != null)
                        {
                            harmony.Patch(executeDialogueCore,
                                postfix: new HarmonyMethod(typeof(Patch_CustomDialogueService_ExecuteDialogue), nameof(Patch_CustomDialogueService_ExecuteDialogue.Postfix)));
                        }
                    }
                }

                // RimTalk v1.2.6+ native speech bubbles: colorize bubble text before drawing so the
                // "原生气泡支持" toggle applies to RimTalk's built-in bubbles (not just Interaction Bubbles).
                Type bubbleDrawerType = AccessTools.TypeByName("RimTalk.UI.SpeechBubbleDrawer");
                if (bubbleDrawerType != null)
                {
                    MethodInfo drawBubblesMethod = AccessTools.Method(bubbleDrawerType, "DrawBubbles");
                    if (drawBubblesMethod != null)
                    {
                        harmony.Patch(drawBubblesMethod,
                            prefix: new HarmonyMethod(typeof(Patch_RimTalkSpeechBubbleDrawer), nameof(Patch_RimTalkSpeechBubbleDrawer.Prefix)));
                    }
                }

                // v1.2.06 "0555FFF" fix: SpeechBubble.ComputeDimensions(float) feeds the RAW Text
                // (which may contain AI-echoed/broken rich tags) into the tag-blind PreWrapText
                // char-by-char wrapper — a tag split mid-way renders its hex as visible text.
                // Prefix strips tags from Text BEFORE wrapping; our colorization runs later on
                // WrappedText and is unaffected. Bind explicitly to the (Single) overload — there
                // is also a parameterless forwarding overload we don't need (AmbiguousMatch guard).
                Type speechBubbleType = AccessTools.TypeByName("RimTalk.UI.SpeechBubble");
                if (speechBubbleType != null)
                {
                    MethodInfo computeDims = AccessTools.Method(speechBubbleType, "ComputeDimensions", new Type[] { typeof(float) });
                    if (computeDims == null)
                        computeDims = AccessTools.Method(speechBubbleType, "ComputeDimensions"); // fallback: sole overload
                    if (computeDims != null)
                    {
                        harmony.Patch(computeDims,
                            prefix: new HarmonyMethod(typeof(Patch_SpeechBubble_ComputeDimensions), nameof(Patch_SpeechBubble_ComputeDimensions.Prefix)));
                    }
                }
            }
            catch (Exception) { }
        }

        public static void ClearCaches()
        {
            _nameToPawnCache.Clear();
            _nameToPawnCacheTime = -9999f;
            _colorizeMemo.Clear();
            _colorizeLru.Clear();
            _stripTagCwt = new System.Runtime.CompilerServices.ConditionalWeakTable<string, StripTagEntry>(); // no Clear() on CWT in net472
            _splitMemo.Clear();
            _hexMemo.Clear();
            _histRowCwt = new System.Runtime.CompilerServices.ConditionalWeakTable<LogItem, HistRowState>();
            _perfSplitQueries = 0; _perfSplitHits = 0; _perfStripQueries = 0; _perfStripHits = 0; _perfMatchQueries = 0; _perfMatchHits = 0; _perfRowQueries = 0; _perfRowHits = 0;
        }

        public static void ClearSessionHistory()
        {
            SessionHistory.Clear();
            RecordedObjects.Clear();
            RecordedTalkIds.Clear();
            _cachedRowHeights.Clear();
            _cachedRowYPositions.Clear();
            _cachedRowHangFirst.Clear();
            _cachedRowHangRest.Clear();
            _cachedTotalHeight = 0f;
            _lastHistoryCount = -1;
        }

        public static string GetRelationshipPrefix(Pawn speaker, Pawn recipient)
        {
            if (speaker == null || recipient == null || speaker.relations == null) return "";
            try
            {
                if (speaker.relations.DirectRelationExists(PawnRelationDefOf.Spouse, recipient) ||
                    speaker.relations.DirectRelationExists(PawnRelationDefOf.Lover, recipient) ||
                    speaker.relations.DirectRelationExists(PawnRelationDefOf.Fiance, recipient))
                {
                    return "♥ ";
                }
                int opinion = speaker.relations.OpinionOf(recipient);
                if (opinion < -80) return "! ";
                if (opinion > 80) return "+ ";
            }
            catch { }
            return "";
        }

        public static Color GetPawnCustomColor(Pawn pawn, string pawnName, out bool isBold)
        {
            isBold = false;
            if (settings == null) return Color.white;

            // RimTalk's player avatar has NO backing Pawn (its name is user-set in RimTalk settings,
            // e.g. "超凡智能"). Keep the player-name color matching RimTalk's native user color so
            // [colonist -> player] arrows look identical to RimTalk's own overlay rendering.
            if (pawn == null && !string.IsNullOrEmpty(pawnName))
            {
                string playerName = Patch_DrawMessageLog_Manual.GetRimTalkPlayerName();
                if (!string.IsNullOrEmpty(playerName) && StripTagsTrimmedCached(pawnName) == playerName)
                {
                    return new Color(1f, 0.85f, 0.4f); // RimTalk native player/user color
                }
            }

            if (settings.IsManualNameEntry(pawnName) && settings.GetCombinedCache().TryGetValue(pawnName, out StyleData style))
            {
                isBold = style.isBold;
                return style.color;
            }
            if (settings.autoApplyFavColor && pawn != null && pawn.RaceProps.Humanlike && pawn.story != null && pawn.story.favoriteColor != null)
            {
                isBold = settings.autoApplyBold;
                return pawn.story.favoriteColor.color;
            }
            if (pawn != null && settings.useFactionColor && pawn.Faction != null)
            {
                return pawn.Faction.Color;
            }
            if (pawn != null && !pawn.RaceProps.Humanlike && settings.enableForNonHumans)
            {
                return settings.nonHumanDefaultColor;
            }
            if (pawn != null && pawn.RaceProps.Humanlike && pawn.HostileTo(Faction.OfPlayer) && settings.enableForEnemies)
            {
                return Color.red;
            }
            if (settings.GetCombinedCache().TryGetValue(pawnName, out StyleData kwStyle))
            {
                isBold = kwStyle.isBold;
                return kwStyle.color;
            }

            return Color.white;
        }

        public static void RecordToSessionHistory(Pawn pawn, string pawnName, string rawDialogue, Pawn recipient = null, string recipientName = null, Guid talkId = default, bool hasKnownTarget = true)
        {
            CurrentProcessingPawn = pawn;

            // ===== ABSOLUTE GUARDRAIL: the recipient can NEVER be the speaker themselves! =====
            // This mathematically prevents [A -> A] chains from ever entering SessionHistory.
            // A self-pointing recipient (e.g. a multi-turn monologue whose ParentTalkId links to the
            // speaker's own previous turn) IS a monologue: disable the chronological fallback too.
            if (recipient != null && (recipient == pawn || recipientName == pawnName))
            {
                recipient = null;
                recipientName = null;
                hasKnownTarget = false;
            }

            // Chronological fallback (previous speaker = recipient). ONLY allowed when the AI actually
            // declared a target for this turn. Monologues (self-talk) and player announcements have NO
            // target — the old unconditional fallback here was the root cause of "新的自言自语指向上一人"
            // (guard cleared the self-pointing recipient, then the fallback re-filled it with the
            // previous speaker).
            if (!hasKnownTarget)
            {
                recipient = null;
                recipientName = null;
            }
            else if (recipient == null && SessionHistory.Count > 0)
            {
                var prevItem = SessionHistory[SessionHistory.Count - 1];
                if (prevItem != null && prevItem.SpeakerPawn != pawn)
                {
                    recipient = prevItem.SpeakerPawn;
                    recipientName = prevItem.PawnName;
                }
            }

            // Re-run the guard after chronological fallback too.
            if (recipient != null && (recipient == pawn || recipientName == pawnName))
            {
                recipient = null;
                recipientName = null;
            }

            Color nameColor = Color.white;
            bool nameBold = false;

            if (settings.enableRimTalkNameColoring)
            {
                nameColor = GetPawnCustomColor(pawn, pawnName, out nameBold);
            }

            string coloredDialogue = ColorizeString(rawDialogue);
            string cleanDialogue = ColorizeStringInternal(rawDialogue, true);

            SessionHistory.Add(new LogItem()
            {
                PawnName = pawnName,
                Content = coloredDialogue,
                CleanContent = cleanDialogue,
                OriginalContent = rawDialogue,
                NameColor = nameColor,
                NameBold = nameBold,
                Timestamp = DateTime.Now.ToShortTimeString(),
                SourceObject = null,
                SpeakerPawn = pawn,
                RecipientPawn = recipient,
                RecipientName = recipientName,
                TalkId = talkId
            });

            CurrentProcessingPawn = null;

            if (SessionHistory.Count >= MaxHistoryCount)
            {
                if (settings.autoExportHistory) ExportChatLog(true, true);
                ClearSessionHistory();
            }
        }

        public void TryPatchInteractionBubbles()
        {
            if (hasBubblesMod) return;
            bool modActive = ModLister.GetActiveModWithIdentifier("Jaxe.Bubbles") != null;
            if (!modActive && ModLister.AllInstalledMods.Any(x => x.Active && x.Name.Contains("Interaction Bubbles"))) modActive = true;
            if (!modActive) return;

            try
            {
                Type targetType = FindBubbleType();
                if (targetType != null)
                {
                    BubblePawnFields.Clear();
                    foreach (var field in AccessTools.GetDeclaredFields(targetType)) { if (field.FieldType == typeof(Pawn)) BubblePawnFields.Add(field); }
                    MethodInfo drawMethod = AccessTools.Method(targetType, "Draw");
                    MethodInfo getTextMethod = AccessTools.Method(targetType, "get_Text");
                    if (drawMethod != null)
                    {
                        harmony.Patch(drawMethod,
                            prefix: new HarmonyMethod(typeof(Patch_Bubbles_Bubble_Draw), nameof(Patch_Bubbles_Bubble_Draw.Prefix)),
                            postfix: new HarmonyMethod(typeof(Patch_Bubbles_Bubble_Draw), nameof(Patch_Bubbles_Bubble_Draw.Postfix)));
                        harmony.Patch(drawMethod, transpiler: new HarmonyMethod(typeof(Patch_CommonTranspiler), nameof(Patch_CommonTranspiler.Transpiler)));
                        hasBubblesMod = true;
                    }
                    if (getTextMethod != null) harmony.Patch(getTextMethod, postfix: new HarmonyMethod(typeof(Patch_Bubbles_Bubble_GetText), nameof(Patch_Bubbles_Bubble_GetText.Postfix)));
                }
            }
            catch (Exception) { }
        }

        private Type FindBubbleType()
        {
            foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies()) { if (asm.GetName().Name == "Bubbles") { Type t = asm.GetType("Bubbles.Bubble"); if (t != null) return t; foreach (var type in asm.GetTypes()) if (type.Name == "Bubble" && AccessTools.Method(type, "Draw") != null) return type; } }
            return AccessTools.TypeByName("InteractionBubbles.Bubble");
        }

        public override string SettingsCategory() => "RTDC_ModName".Translate();

        public static string ColorizeStringForBubbles(string input)
        {
            if (settings == null || !settings.enableBubblesSync) return input;
            return ColorizeString(input);
        }

        // v1.2.08: name->pawn cache now expires (was unbounded — dead/renamed pawns kept returning
        // stale references). 60s TTL + cleared on map change (MapComp tick below) and ClearCaches().
        private static float _nameToPawnCacheTime = -9999f;
        public static Pawn FindPawnByName(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            string cleanName = StripTagsCached(name);
            if (Time.unscaledTime - _nameToPawnCacheTime > 60f)
            {
                _nameToPawnCache.Clear();
                _nameToPawnCacheTime = Time.unscaledTime;
            }
            if (_nameToPawnCache.TryGetValue(cleanName, out Pawn cachedPawn)) return cachedPawn;
            if (Current.ProgramState != ProgramState.Playing || Current.Game == null || Current.Game.Maps == null) return null;
            var pawns = PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive;
            if (pawns == null) return null;
            foreach (var p in pawns) { if (p != null && p.Name != null && p.Name.ToStringShort == cleanName) { _nameToPawnCache[cleanName] = p; return p; } }
            _nameToPawnCache[cleanName] = null;
            return null;
        }

        public static string ColorizeString(string input) => ColorizeStringInternal(input, false);

        // Bounded memo for the overlay dialogue path: the same plain text is re-colored every GUI frame
        // (the cache line persists between frames), so cache input->output to avoid re-running the
        // keyword regex + bracket walk per frame. Cleared on settings rebuild (RebuildCache).
        // v1.2.08: switched from "clear-all-at-96" to LRU eviction — the old scheme periodically lost
        // EVERY hit at once and re-colored the whole overlay in a single frame (allocation spike).
        private static readonly LinkedList<string> _colorizeLru = new LinkedList<string>();
        private static readonly Dictionary<string, string> _colorizeMemo = new Dictionary<string, string>();
        private const int ColorizeMemoCapacity = 96;

        public static string ColorizeStringCached(string plainInput)
        {
            if (string.IsNullOrEmpty(plainInput)) return plainInput;
            // v1.2.10: speech-effect rows must BYPASS the text-keyed memo. The memo is keyed by the
            // plain input only, so (a) a medicated pawn's text could collide with a normal pawn's
            // cached plain result, and (b) a rainbow row would freeze on one cached animation frame.
            // v1.2.12: the overlay renders effect rows directly from the row's own speaker, so this
            // bypass now only serves hypothetical future callers — kept as a safety net because it is
            // cheap and prevents the cross-pawn memo pollution from ever returning.
            if (settings != null && settings.isGlobalEnabled && settings.enableChatColoring)
            {
                int eff = GetSpeechEffectKind(CurrentProcessingPawn);
                if (eff == 1) return GenerateRainbowText(plainInput);
                if (eff == 2) return ColorizeString(plainInput);
            }
            string cached;
            if (_colorizeMemo.TryGetValue(plainInput, out cached))
            {
                var node = _colorizeLru.FindLast(plainInput); // O(n) but n<=96, only on hit
                if (node != null) { _colorizeLru.Remove(node); _colorizeLru.AddLast(plainInput); }
                return cached;
            }
            string output = ColorizeString(plainInput);
            if (_colorizeMemo.Count >= ColorizeMemoCapacity)
            {
                string evict = _colorizeLru.First.Value;
                _colorizeLru.RemoveFirst();
                _colorizeMemo.Remove(evict);
            }
            _colorizeMemo[plainInput] = output;
            _colorizeLru.AddLast(plainInput);
            return output;
        }

        public static string ColorizeStringInternal(string input, bool forbidEffects)
        {
            if (settings == null || !settings.isGlobalEnabled || !settings.enableChatColoring) return input;
            if (string.IsNullOrEmpty(input)) return input;

            Pawn targetPawn = CurrentProcessingPawn;
            if (!IsDrawingBubble && targetPawn == null)
            {
                Match match = Regex.Match(input, @"^\[(.*?)\]");
                if (match.Success) targetPawn = FindPawnByName(match.Groups[1].Value);
            }

            if (!forbidEffects && targetPawn != null && !targetPawn.Dead && targetPawn.health != null)
            {
                var hediffSet = targetPawn.health.hediffSet;
                if (hediffSet != null)
                {
                    if (settings.enableRainbowEffect && hediffSet.HasHediff(HediffDef.Named(RainbowHediffDefName))) return GenerateRainbowText(input);
                    if (settings.enableBlackWhiteEffect && hediffSet.HasHediff(HediffDef.Named(BlackWhiteHediffDefName))) return GenerateBlackWhiteText(input);
                }
            }

            string result = input;

            if (settings.enableSelfTalkColor)
            {
                result = ColorizeSelfTalkWithNesting(result);
            }

            Regex cachedRegex = settings.GetCachedRegex();
            Dictionary<string, StyleData> cache = settings.GetCombinedCache();
            if (cachedRegex != null && cache != null)
            {
                result = cachedRegex.Replace(result, (Match m) => {
                    string key = m.Value;
                    if (key.StartsWith("<")) return key;
                    if (cache.TryGetValue(key, out StyleData style))
                    {
                        string hex = ColorUtility.ToHtmlStringRGB(style.color);
                        string replacement = $"<color=#{hex}>{key}</color>";
                        if (style.isBold) replacement = $"<b>{replacement}</b>";
                        return replacement;
                    }
                    return key;
                });
            }
            return result;
        }

        private static string ColorizeSelfTalkWithNesting(string input)
        {
            if (string.IsNullOrEmpty(input)) return input;
            StringBuilder sb = new StringBuilder();
            int i = 0;

            while (i < input.Length)
            {
                char c = input[i];

                bool customMatched = false;
                if (settings.bracketStyleEntries != null)
                {
                    foreach (var entry in settings.bracketStyleEntries)
                    {
                        if (string.IsNullOrEmpty(entry.openSymbol) || string.IsNullOrEmpty(entry.closeSymbol)) continue;
                        if (c != entry.openSymbol[0]) continue;
                        if (i + entry.openSymbol.Length > input.Length) continue;
                        if (input.Substring(i, entry.openSymbol.Length) != entry.openSymbol) continue;

                        int searchStart = i + entry.openSymbol.Length;
                        int closeIdx = -1;
                        for (int j = searchStart; j <= input.Length - entry.closeSymbol.Length; j++)
                        {
                            if (input.Substring(j, entry.closeSymbol.Length) == entry.closeSymbol)
                            {
                                closeIdx = j;
                                break;
                            }
                        }

                        if (closeIdx != -1)
                        {
                            string fullMatch = input.Substring(i, closeIdx + entry.closeSymbol.Length - i);
                            string hex = ColorUtility.ToHtmlStringRGBA(entry.color);
                            string styledPart = $"<color=#{hex}>{fullMatch}</color>";
                            if (entry.isItalic) styledPart = $"<i>{styledPart}</i>";
                            if (entry.isBold) styledPart = $"<b>{styledPart}</b>";
                            sb.Append(styledPart);
                            i = closeIdx + entry.closeSymbol.Length;
                            customMatched = true;
                            break;
                        }
                    }
                }
                if (customMatched) continue;

                if (c == '(' || c == '（' || c == '【' || c == '*')
                {
                    int endIndex = -1;

                    if (c == '*')
                    {
                        int nextStar = input.IndexOf('*', i + 1);
                        if (nextStar != -1) endIndex = nextStar;
                    }
                    else
                    {
                        char opener = c;
                        char closer = (c == '(') ? ')' : (c == '（') ? '）' : '】';
                        int depth = 1;

                        for (int j = i + 1; j < input.Length; j++)
                        {
                            if (input[j] == opener)
                            {
                                depth++;
                            }
                            else if (input[j] == closer)
                            {
                                depth--;
                                if (depth == 0)
                                {
                                    endIndex = j;
                                    break;
                                }
                            }
                        }
                    }

                    if (endIndex != -1)
                    {
                        string fullMatch = input.Substring(i, endIndex - i + 1);
                        bool isKaomoji = IsLikelyKaomoji(fullMatch);

                        if (isKaomoji)
                        {
                            if (settings.enableKaomojiColoring)
                            {
                                Color finalColor = settings.kaomojiColor;
                                string hex = ColorUtility.ToHtmlStringRGBA(finalColor);
                                string styledPart = $"<color=#{hex}>{fullMatch}</color>";
                                if (settings.kaomojiBold) styledPart = $"<b>{styledPart}</b>";
                                sb.Append(styledPart);
                            }
                            else
                            {
                                sb.Append(fullMatch);
                            }
                        }
                        else
                        {
                            Color finalColor = settings.selfTalkColor;
                            string hex = ColorUtility.ToHtmlStringRGBA(finalColor);
                            string styledPart = $"<color=#{hex}>{fullMatch}</color>";
                            if (settings.selfTalkItalic) styledPart = $"<i>{styledPart}</i>";
                            if (settings.selfTalkBold) styledPart = $"<b>{styledPart}</b>";
                            sb.Append(styledPart);
                        }

                        i = endIndex + 1;
                        continue;
                    }
                }
                sb.Append(c);
                i++;
            }
            return sb.ToString();
        }

        private static bool IsLikelyKaomoji(string input)
        {
            if (string.IsNullOrEmpty(input) || input.Length < 2) return false;
            string content = input.Substring(1, input.Length - 2);

            if (Regex.IsMatch(content, @"[\u4e00-\u9fa5]"))
            {
                string fakeKanji = "口皿益罒一二三川丁人入八乂";
                bool hasRealMeaning = false;
                foreach (char c in content)
                {
                    if (c >= 0x4e00 && c <= 0x9fa5 && !fakeKanji.Contains(c))
                    {
                        hasRealMeaning = true; break;
                    }
                }
                if (hasRealMeaning) return false;
            }

            char[] unambiguousSymbols = new char[] {
                '_', '^', '=', '-', '°', 'º', '•', '●', '⊙', '✪', '○', '⊕', '◎', '˙', '¨',
                '˘', '´', '`', '¯', '￣', '‾', '＿', '—', '–', '~', '～', 'ˇ', 'ˆ',
                '/', '\\', 'ノ', 'ﾉ', 'ヽ', '╰', '╯', '╭', '╮', '┐', '┌', '└', '┘',
                ';', '；', 'ㆀ', '#', '╬', 'ﾒ', '凸',
                '♥', '♡', '❤', '❥', '★', '☆', '✧', '✦', '⋆', '♪', '♩', '♫', '♬',
                '⁺', '⁻', 'ˊ', 'ˋ', 'ᐟ', 'ᐠ', 'ᑊ',
                '□', '▽', '△', '▲', '▼', '◄', '►', '︿', '﹀', '︹', '︺', '◇', '◆',
                '╥', '∏', 'π', '┬', '┴', '┰', '┯', '┻', '━', '┳', '┷', '┸',
                '|', '¦', '┆', '┊', '│', '┃',
                '←', '↑', '→', '↓', '↔', '↕',
                '░', '▒', '▓', '█', '▌', '▐', '▀', '▄',
                '◞', '◟', '◜', '◝', '‸', '◠', '◡', '⊂', '⊃', '∩', '∪',
                'ω', '∀', 'Д', 'д', 'ε', 'з', 'Ψ', 'Φ', 'φ', 'ι', 'Θ', 'θ', 'Ω', 'ʊ',
                'ー', 'ヮ', 'ワ', 'ロ', 'ミ', 'シ', 'ツ',
                'ಠ', 'ರ', 'ೃ', 'ಥ', 'ఠ', 'ల', 'ஂ', 'ൠ', 'ළ', 'ஞ',
                '๑', 'و', '٩', '۶', '໒', '꒡', 'ꆜ', '꒝', '꒢',
                '༶', '༚', '෴', 'ᶘ', 'ᶅ', 'ᴥ', 'ʋ', 'ʕ', 'ʔ',
                'Ꙩ', 'ꙩ', 'Ꙫ', 'ꙫ', 'ʘ',
                '©', '®', '†', '‡', '§', '¶', '∞', '', '✕', '✖', '✚', '✛',
                '✿', '❀', '❁', '✾', '❃', '❋', '⚘', '☁', '☀', '☂', '☃', '☄'
            };
            if (content.IndexOfAny(unambiguousSymbols) >= 0) return true;

            string[] riskyKaomojiParts = new string[] {
                "QAQ", "TAT", "QWQ", "XD", "ORZ", "OTL", "XDD", "T_T", "P_P", "O_O",
                "UWU", "OWO", "TVT", "O.O", "Q.Q"
            };
            string upper = content.ToUpper();
            foreach (var tk in riskyKaomojiParts) if (upper.Contains(tk)) return true;

            if (!Regex.IsMatch(content, @"[a-zA-Z]")) return true;
            return false;
        }

        // v1.2.10: which speech-effect should render for this pawn right now.
        // 0 = none, 1 = rainbow (animated — must never be cache-stabilized), 2 = black & white.
        // One cheap hediff scan; called per visible overlay row per frame (RowState skip gate)
        // and by the colorize wrappers. Defs are resolved once via GetNamedSilentFailed (no log spam).
        private static HediffDef _rainbowHediffDef, _blackWhiteHediffDef, _speechCalmHediffDef;
        private static TraitDef _shamateTraitDef, _zangaiTraitDef;
        public static int GetSpeechEffectKind(Pawn pawn)
        {
            if (pawn == null || pawn.Dead || pawn.health == null || pawn.health.hediffSet == null) return 0;
            var s = settings;
            if (s == null || (!s.enableRainbowEffect && !s.enableBlackWhiteEffect)) return 0;
            var hs = pawn.health.hediffSet;
            if (s.enableRainbowEffect)
            {
                if (_rainbowHediffDef == null) _rainbowHediffDef = DefDatabase<HediffDef>.GetNamedSilentFail(RainbowHediffDefName);
                if (_rainbowHediffDef != null && hs.HasHediff(_rainbowHediffDef)) return 1;
            }
            if (s.enableBlackWhiteEffect)
            {
                if (_blackWhiteHediffDef == null) _blackWhiteHediffDef = DefDatabase<HediffDef>.GetNamedSilentFail(BlackWhiteHediffDefName);
                if (_blackWhiteHediffDef != null && hs.HasHediff(_blackWhiteHediffDef)) return 2;
            }
            // v1.2.11: permanent trait effects (杀马特 = rainbow / 葬爱家族 = B&W wave), suppressed for
            // 3 in-game days by the 环缘水 "清语静心" hediff (drug effects above are not suppressed —
            // the soup removes those hediffs outright instead).
            if (pawn.story != null && pawn.story.traits != null)
            {
                if (_speechCalmHediffDef == null) _speechCalmHediffDef = DefDatabase<HediffDef>.GetNamedSilentFail("RimTalk_SpeechCalm");
                if (_speechCalmHediffDef == null || !hs.HasHediff(_speechCalmHediffDef))
                {
                    if (s.enableRainbowEffect)
                    {
                        if (_shamateTraitDef == null) _shamateTraitDef = DefDatabase<TraitDef>.GetNamedSilentFail("RTDC_Shamate");
                        if (_shamateTraitDef != null && pawn.story.traits.HasTrait(_shamateTraitDef)) return 1;
                    }
                    if (s.enableBlackWhiteEffect)
                    {
                        if (_zangaiTraitDef == null) _zangaiTraitDef = DefDatabase<TraitDef>.GetNamedSilentFail("RTDC_Zangai");
                        if (_zangaiTraitDef != null && pawn.story.traits.HasTrait(_zangaiTraitDef)) return 2;
                    }
                }
            }
            return 0;
        }

        // v1.2.11: trait-effect queries shared with the RimTalk prompt hook (suppression-aware —
        // a pawn under 环缘水's 清语静心 speaks normally and gets no style instruction either).
        public static bool TraitEffectsSuppressed(Pawn pawn)
        {
            if (pawn == null || pawn.health == null || pawn.health.hediffSet == null) return true;
            if (_speechCalmHediffDef == null) _speechCalmHediffDef = DefDatabase<HediffDef>.GetNamedSilentFail("RimTalk_SpeechCalm");
            return _speechCalmHediffDef != null && pawn.health.hediffSet.HasHediff(_speechCalmHediffDef);
        }
        public static bool HasShamateTrait(Pawn pawn)
        {
            if (pawn == null || pawn.story == null || pawn.story.traits == null) return false;
            if (_shamateTraitDef == null) _shamateTraitDef = DefDatabase<TraitDef>.GetNamedSilentFail("RTDC_Shamate");
            return _shamateTraitDef != null && pawn.story.traits.HasTrait(_shamateTraitDef);
        }
        public static bool HasZangaiTrait(Pawn pawn)
        {
            if (pawn == null || pawn.story == null || pawn.story.traits == null) return false;
            if (_zangaiTraitDef == null) _zangaiTraitDef = DefDatabase<TraitDef>.GetNamedSilentFail("RTDC_Zangai");
            return _zangaiTraitDef != null && pawn.story.traits.HasTrait(_zangaiTraitDef);
        }

        public static string GenerateRainbowText(string input)
        {
            float currentTime = Time.realtimeSinceStartup;
            string cacheKey = input;
            if (_rainbowCache.TryGetValue(cacheKey, out RainbowCacheEntry cached))
            {
                if (currentTime - cached.lastUpdateTime < RainbowCacheUpdateInterval)
                {
                    return cached.cachedText;
                }
            }
            StringBuilder sb = new StringBuilder();
            float timeOffset = currentTime * 2f;
            int cleanCharIndex = 0;
            for (int i = 0; i < input.Length; i++)
            {
                char c = input[i];
                if (c == '<') { int closeIndex = input.IndexOf('>', i); if (closeIndex != -1) { sb.Append(input.Substring(i, closeIndex - i + 1)); i = closeIndex; continue; } }
                if (char.IsWhiteSpace(c)) { sb.Append(c); continue; }
                float hue = (cleanCharIndex * 0.1f - timeOffset) % 1f; if (hue < 0) hue += 1f;
                Color rainbowColor = Color.HSVToRGB(hue, 0.8f, 1f);
                string hex = ColorUtility.ToHtmlStringRGB(rainbowColor);
                sb.Append($"<color=#{hex}>{c}</color>"); cleanCharIndex++;
            }
            string result = sb.ToString();
            _rainbowCache[cacheKey] = new RainbowCacheEntry { cachedText = result, lastUpdateTime = currentTime };
            if (_rainbowCache.Count > 50)
            {
                var keysToRemove = _rainbowCache.OrderBy(x => x.Value.lastUpdateTime).Take(20).Select(x => x.Key).ToList();
                foreach (var key in keysToRemove) _rainbowCache.Remove(key);
            }
            return result;
        }

        // v1.2.11: gray hex lookup (R=G=B wave values) — precomputed lazily, zero alloc after warmup.
        private static readonly string[] _grayHex = new string[256];
        private static string GrayHex(int v) { v = v < 0 ? 0 : (v > 255 ? 255 : v); return _grayHex[v] ?? (_grayHex[v] = v.ToString("X2")); }

        // Black & white wave (v1.2.11 方案B): keeps the alternating bold structure but lets the gray
        // level travel like a ripple ("piano-key light"). Same self-throttled cache pattern as the
        // rainbow, with a lazier 200ms refresh (~5 fps feel is plenty for a slow ripple; allocation
        // is 1/4 of the rainbow's).
        private static Dictionary<string, RainbowCacheEntry> _bwCache = new Dictionary<string, RainbowCacheEntry>();
        internal const float BlackWhiteCacheUpdateInterval = 0.2f;

        public static string GenerateBlackWhiteText(string input)
        {
            float currentTime = Time.realtimeSinceStartup;
            string cacheKey = input;
            if (_bwCache.TryGetValue(cacheKey, out RainbowCacheEntry cached))
            {
                if (currentTime - cached.lastUpdateTime < BlackWhiteCacheUpdateInterval)
                {
                    return cached.cachedText;
                }
            }
            StringBuilder sb = new StringBuilder();
            float t = currentTime * 3f;                       // wave phase (rad/s)
            const float phaseStep = 0.55f;                    // inter-char phase shift (char spacing)
            const int groupSize = 2;                          // v1.2.12: chars per <color> tag (was 1) — halves the tag count 1.7's IMGUI must re-parse every tick
            int cleanCharIndex = 0;
            int groupCount = 0;
            for (int i = 0; i < input.Length; )
            {
                char c = input[i];
                if (c == '<') { int closeIndex = input.IndexOf('>', i); if (closeIndex != -1) { sb.Append(input.Substring(i, closeIndex - i + 1)); i = closeIndex + 1; continue; } }
                if (char.IsWhiteSpace(c)) { sb.Append(c); i++; continue; }
                // collect up to groupSize renderable chars into ONE color run
                int start = i;
                int chars = 0;
                while (i < input.Length && chars < groupSize)
                {
                    char g = input[i];
                    if (chars > 0 && (g == '<' || char.IsWhiteSpace(g))) break;
                    i++; chars++;
                }
                float wave = 0.5f + 0.5f * Mathf.Sin(cleanCharIndex * phaseStep - t);
                int gray = (int)(102f + (255f - 102f) * wave); // 0x66 .. 0xFF
                string hex = GrayHex(gray);
                if (groupCount % 2 == 0) sb.Append("<b><color=#").Append(hex).Append(hex).Append(hex).Append('>');
                else sb.Append("<color=#").Append(hex).Append(hex).Append(hex).Append('>');
                sb.Append(input, start, chars);
                if (groupCount % 2 == 0) sb.Append("</color></b>");
                else sb.Append("</color>");
                cleanCharIndex += chars;
                groupCount++;
            }
            string result = sb.ToString();
            _bwCache[cacheKey] = new RainbowCacheEntry { cachedText = result, lastUpdateTime = currentTime };
            if (_bwCache.Count > 50)
            {
                var keysToRemove = _bwCache.OrderBy(x => x.Value.lastUpdateTime).Take(20).Select(x => x.Key).ToList();
                foreach (var key in keysToRemove) _bwCache.Remove(key);
            }
            return result;
        }

        private static string GetArchiveName()
        {
            if (Find.FactionManager != null && Faction.OfPlayer != null)
                return Faction.OfPlayer.Name;
            return "UnknownSave";
        }

        private static bool isChineseLanguage()
        {
            if (LanguageDatabase.activeLanguage == null) return false;
            string folder = LanguageDatabase.activeLanguage.folderName ?? "";
            string friendly = LanguageDatabase.activeLanguage.FriendlyNameEnglish ?? "";
            return folder.IndexOf("Chinese", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   friendly.IndexOf("Chinese", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static void GetExportTitles(out string tabTitle, out string pageHeader, out string subHeader)
        {
            string dateStr = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            string saveName = GetArchiveName();
            if (isChineseLanguage()) { tabTitle = $"言出多彩记录-{dateStr} by Maiya0126"; pageHeader = "由边缘世谭-言出多彩导出 by Maiya0126"; subHeader = $"{saveName}-{dateStr}"; }
            else { tabTitle = $"RimTalk DynamicColors Log-{dateStr} by Maiya0126"; pageHeader = "Exported by RimTalk DynamicColors by Maiya0126"; subHeader = $"{saveName}-{dateStr}"; }
        }

        public static void ApplyTabVisibility()
        {
            MainButtonDef def = DefDatabase<MainButtonDef>.GetNamed("RTDC_HistoryTab", false);
            if (def != null) { def.buttonVisible = settings.showHistoryTab; }
        }

        private static readonly char[] BreakChars = new[] { ' ', ',', '.', '，', '。', '！', '？', '、', '；', ';', ':', '：' };

        private static int SnapOutsideTags(string text, int pos)
        {
            if (pos <= 0) return 0;
            if (pos >= text.Length) return text.Length;

            int lastOpen = text.LastIndexOf('<', pos - 1);
            if (lastOpen >= 0)
            {
                int nextClose = text.IndexOf('>', lastOpen);
                if (nextClose >= pos)
                {
                    return lastOpen;
                }
            }
            return pos;
        }

        private static string BuildCandidateWithClosedTags(string text, int cutPos, out List<string> openTags)
        {
            openTags = new List<string>();
            string sub = text.Substring(0, cutPos);
            StringBuilder sb = new StringBuilder(sub);

            int i = 0;
            while (i < sub.Length)
            {
                if (sub[i] == '<')
                {
                    int close = sub.IndexOf('>', i);
                    if (close > i)
                    {
                        string tag = sub.Substring(i, close - i + 1);
                        if (tag.StartsWith("</"))
                        {
                            if (openTags.Count > 0)
                                openTags.RemoveAt(openTags.Count - 1);
                        }
                        else
                        {
                            openTags.Add(tag);
                        }
                        i = close + 1;
                        continue;
                    }
                }
                i++;
            }

            while (sb.Length > 0 && char.IsWhiteSpace(sb[sb.Length - 1]))
            {
                sb.Length--;
            }

            for (int t = openTags.Count - 1; t >= 0; t--)
            {
                string tag = openTags[t];
                if (tag.StartsWith("<color", StringComparison.OrdinalIgnoreCase))
                    sb.Append("</color>");
                else if (tag.StartsWith("<b", StringComparison.OrdinalIgnoreCase))
                    sb.Append("</b>");
                else if (tag.StartsWith("<i", StringComparison.OrdinalIgnoreCase))
                    sb.Append("</i>");
            }

            return sb.ToString();
        }

        private static void SplitAtWidth(string text, float firstWidth, int searchLimit, string extraAfter, out string firstLine, out string rest)
        {
            int low = 1;
            int high = searchLimit;
            int best = 0;

            while (low <= high)
            {
                int mid = (low + high) / 2;
                int safeMid = SnapOutsideTags(text, mid);
                if (safeMid <= 0)
                {
                    high = mid - 1;
                    continue;
                }

                string candidate = BuildCandidateWithClosedTags(text, safeMid, out _);
                if (Text.CalcSize(candidate).x <= firstWidth)
                {
                    best = safeMid;
                    low = mid + 1;
                }
                else
                {
                    high = mid - 1;
                }
            }

            if (best <= 0)
            {
                firstLine = "";
                rest = text;
                if (!string.IsNullOrEmpty(extraAfter)) rest += "\n" + extraAfter;
                return;
            }

            int breakIdx = text.LastIndexOfAny(BreakChars, best - 1);
            if (breakIdx > best / 2)
            {
                int safeBreak = SnapOutsideTags(text, breakIdx + 1);
                if (safeBreak > 0 && safeBreak <= best)
                {
                    best = safeBreak;
                }
            }

            firstLine = BuildCandidateWithClosedTags(text, best, out List<string> openTags);
            string remainder = text.Substring(best, searchLimit - best).TrimStart();
            StringBuilder restSb = new StringBuilder();
            for (int t = 0; t < openTags.Count; t++)
                restSb.Append(openTags[t]);

            restSb.Append(remainder);
            if (!string.IsNullOrEmpty(extraAfter))
            {
                if (restSb.Length > 0 && !remainder.EndsWith("\n"))
                    restSb.Append('\n');
                restSb.Append(extraAfter);
            }

            rest = restSb.ToString();
            if (string.IsNullOrEmpty(rest?.Trim())) rest = null;
        }

        /// <summary>
        /// 悬挂缩进断行（参考 RimTuber 弹幕窗）：把富文本 text 按 firstWidth 截出首行，剩余行放入 rest，
        /// 并在截断处自动补齐/重开未闭合的富文本标签，防止断行破坏 rich text。
        /// 严格处理 '\n'：首行绝不能包含换行符；若文本含换行，以第一行换行为硬性边界，杜绝第二行被覆盖遮挡。
        /// v1.2.08: memo 包装——同一文本引用+宽度+字号重复查询（每帧固定 2 次/行）直接返回缓存结果，
        /// 二分断行（8×Substring/CalcSize）在稳态帧完全消失。文本被重写后引用变化自动失效。
        /// </summary>
        private static readonly Dictionary<string, object[]> _splitMemo = new Dictionary<string, object[]>();
        public static void SplitRichTextFirstLine(string richText, float firstWidth, out string firstLine, out string rest)
        {
            if (!string.IsNullOrEmpty(richText))
            {
                object[] slot;
                if (_splitMemo.TryGetValue(richText, out slot))
                {
                    if ((float)slot[1] == firstWidth && (float)slot[2] == Text.fontStyles[(int)GameFont.Small].fontSize)
                    {
                        firstLine = (string)slot[3];
                        rest = (string)slot[4];
                        PerfCounter_Split(true);
                        return;
                    }
                }
                SplitRichTextFirstLineCore(richText, firstWidth, out firstLine, out rest);
                if (_splitMemo.Count > 64) _splitMemo.Clear();
                _splitMemo[richText] = new object[] { null, firstWidth, (float)Text.fontStyles[(int)GameFont.Small].fontSize, firstLine, rest };
                return;
            }
            firstLine = richText ?? "";
            rest = null;
        }

        private static void SplitRichTextFirstLineCore(string richText, float firstWidth, out string firstLine, out string rest)
        {
            firstLine = richText ?? "";
            rest = null;
            if (string.IsNullOrEmpty(firstLine)) return;

            int newlineIdx = firstLine.IndexOf('\n');
            if (newlineIdx >= 0)
            {
                int line1End = newlineIdx;
                if (line1End > 0 && firstLine[line1End - 1] == '\r')
                    line1End--;

                string beforeNewline = firstLine.Substring(0, line1End);
                string afterNewline = firstLine.Substring(newlineIdx + 1);

                int safeLen = SnapOutsideTags(beforeNewline, beforeNewline.Length);
                string candidate = BuildCandidateWithClosedTags(beforeNewline, safeLen, out _);

                if (Text.CalcSize(candidate).x <= firstWidth)
                {
                    firstLine = BuildCandidateWithClosedTags(beforeNewline, safeLen, out List<string> openTags);
                    if (string.IsNullOrEmpty(afterNewline))
                    {
                        rest = null;
                    }
                    else
                    {
                        StringBuilder restSb = new StringBuilder();
                        for (int t = 0; t < openTags.Count; t++)
                            restSb.Append(openTags[t]);
                        restSb.Append(afterNewline);
                        rest = restSb.ToString();
                    }
                    return;
                }

                SplitAtWidth(firstLine, firstWidth, line1End, afterNewline, out firstLine, out rest);
                return;
            }

            if (Text.CalcSize(firstLine).x <= firstWidth) return;

            SplitAtWidth(firstLine, firstWidth, firstLine.Length, null, out firstLine, out rest);
        }

        // ==============================================================
        // [修改核心] 历史记录绘制 (加入了头像渲染支持)
        // ==============================================================
        public static void DrawHistoryArea(Listing_Standard listing, float width, float viewHeightParam = 300f)
        {
            listing.Label("<b>" + "RTDC_ChatHistoryViewer".Translate() + "</b>");

            string bufferCount = "RTDC_BufferStatus".Translate(SessionHistory.Count, 200);
            Widgets.Label(listing.GetRect(20f), bufferCount);

            Rect filterRow = listing.GetRect(30f);
            float filterW = (width - 20f) / 3f;

            HashSet<string> speakers = new HashSet<string>();
            foreach (var item in SessionHistory) if (!string.IsNullOrEmpty(item.PawnName)) speakers.Add(item.PawnName);
            List<string> speakerList = speakers.OrderBy(x => x).ToList();
            speakerList.Insert(0, "All");

            if (Widgets.ButtonText(new Rect(filterRow.x, filterRow.y, filterW - 5f, 24f), "Filter: " + filterPawnName))
            {
                List<FloatMenuOption> options = new List<FloatMenuOption>();
                foreach (var name in speakerList) options.Add(new FloatMenuOption(name, () => filterPawnName = name));
                Find.WindowStack.Add(new FloatMenu(options));
            }

            if (filterPawnName != "All")
            {
                string modeLabel = filterDimMode ? "Mode: Dim Others" : "Mode: Hide Others";
                if (isChineseLanguage()) modeLabel = filterDimMode ? "模式: 淡化他人" : "模式: 隐藏他人";
                if (Widgets.ButtonText(new Rect(filterRow.x + filterW, filterRow.y, filterW - 5f, 24f), modeLabel)) filterDimMode = !filterDimMode;
            }

            Rect autoExportRect = new Rect(filterRow.x + filterW * 2, filterRow.y, filterW, 24f);
            Widgets.CheckboxLabeled(autoExportRect, "RTDC_QuickAutoExport".Translate(), ref settings.autoExportHistory);
            TooltipHandler.TipRegion(autoExportRect, "RTDC_QuickAutoExportTip".Translate());

            listing.Gap(5f);

            listing.Label("RTDC_HistoryInfo".Translate(), -1f, null);

            Rect viewerRect = listing.GetRect(viewHeightParam);
            Widgets.DrawBoxSolid(viewerRect, new Color(0.1f, 0.1f, 0.1f, 0.5f));
            Widgets.DrawBox(viewerRect);

            List<LogItem> displayList = new List<LogItem>();
            if (filterPawnName == "All") displayList = SessionHistory;
            else
            {
                if (filterDimMode) displayList = SessionHistory;
                else displayList = SessionHistory.Where(x => x.PawnName == filterPawnName).ToList();
            }

            float avatarSpace = settings.showAvatarInHistory ? 28f : 0f;
            float viewWidth = viewerRect.width - 20f;

            bool needRecalculate = _lastHistoryCount != displayList.Count
                || _lastFilterName != filterPawnName
                || _lastDimMode != filterDimMode
                || _lastHangState != settings.hangIndentHistory
                || _lastAvatarState != settings.showAvatarInHistory
                || _lastArrowState != settings.showDirectionalArrowInHistory
                || Math.Abs(_lastViewWidth - viewWidth) > 1f;
            if (needRecalculate)
            {
                _cachedRowHeights.Clear();
                _cachedRowYPositions.Clear();
                _cachedRowHangFirst.Clear();
                _cachedRowHangRest.Clear();
                _cachedTotalHeight = 0f;

                for (int i = 0; i < displayList.Count; i++)
                {
                    var item = displayList[i];
                    string badge = "";
                    if (settings.enableRelationEffects && item.SpeakerPawn != null && item.RecipientPawn != null)
                    {
                        badge = GetRelationshipPrefix(item.SpeakerPawn, item.RecipientPawn);
                    }
                    string cleanPawnName = StripTagsTrimmedCached(item.PawnName);
                    string cleanRecipient = string.IsNullOrEmpty(item.RecipientName) ? "" : StripTagsTrimmedCached(item.RecipientName);

                    string displayNameStr = (settings.showDirectionalArrowInHistory && !string.IsNullOrEmpty(cleanRecipient))
                        ? $"[{badge}{cleanPawnName} -> {cleanRecipient}]"
                        : $"[{cleanPawnName}]";

                    Vector2 nameSize = Text.CalcSize(displayNameStr);
                    float textWidth = Mathf.Max(40f, viewWidth - (nameSize.x + 15f) - avatarSpace);

                    bool isItemDimmed = (filterPawnName != "All" && filterDimMode && item.PawnName != filterPawnName);
                    string textToProcess = isItemDimmed ? item.CleanContent : item.Content;

                    float rowHeight;
                    if (settings.hangIndentHistory)
                    {
                        float restW = Mathf.Max(40f, viewWidth - avatarSpace - 5f);
                        SplitRichTextFirstLine(textToProcess, textWidth, out string fl, out string rest);
                        _cachedRowHangFirst.Add(fl);
                        _cachedRowHangRest.Add(rest);

                        float firstH = Mathf.Max(24f, Text.LineHeightOf(GameFont.Small));
                        if (string.IsNullOrEmpty(rest))
                        {
                            rowHeight = firstH;
                        }
                        else
                        {
                            float restH = Text.CalcHeight(rest, restW);
                            rowHeight = firstH + restH + 2f;
                        }
                    }
                    else
                    {
                        _cachedRowHangFirst.Add(null);
                        _cachedRowHangRest.Add(null);
                        float textHeight = Text.CalcHeight(item.CleanContent, textWidth);
                        rowHeight = Mathf.Max(24f, textHeight);
                    }

                    _cachedRowYPositions.Add(_cachedTotalHeight);
                    _cachedRowHeights.Add(rowHeight);
                    _cachedTotalHeight += rowHeight;
                }

                _lastHistoryCount = displayList.Count;
                _lastFilterName = filterPawnName;
                _lastDimMode = filterDimMode;
                _lastHangState = settings.hangIndentHistory;
                _lastAvatarState = settings.showAvatarInHistory;
                _lastArrowState = settings.showDirectionalArrowInHistory;
                _lastViewWidth = viewWidth;
            }

            Rect contentRect = new Rect(0, 0, viewWidth, _cachedTotalHeight);
            Widgets.BeginScrollView(viewerRect, ref logViewerScrollPos, contentRect);

            float visibleTop = logViewerScrollPos.y;
            float visibleBottom = logViewerScrollPos.y + viewerRect.height;

            int firstVisibleIndex = -1;
            int lastVisibleIndex = -1;
            for (int i = 0; i < _cachedRowYPositions.Count; i++)
            {
                float rowTop = _cachedRowYPositions[i];
                float rowBottom = rowTop + _cachedRowHeights[i];
                if (rowBottom >= visibleTop && rowTop <= visibleBottom)
                {
                    if (firstVisibleIndex < 0) firstVisibleIndex = i;
                    lastVisibleIndex = i;
                }
            }

            if (firstVisibleIndex < 0) firstVisibleIndex = 0;
            if (lastVisibleIndex < 0) lastVisibleIndex = displayList.Count - 1;
            lastVisibleIndex = Mathf.Min(lastVisibleIndex, displayList.Count - 1);

            for (int i = firstVisibleIndex; i <= lastVisibleIndex; i++)
            {
                var item = displayList[i];
                float curY = _cachedRowYPositions[i];
                float rowHeight = _cachedRowHeights[i];
                bool isDimmed = (filterPawnName != "All" && filterDimMode && item.PawnName != filterPawnName);

                Color originalGuiColor = GUI.color;
                if (isDimmed) GUI.color = new Color(1f, 1f, 1f, 0.3f);

                string contentToShow = isDimmed ? item.CleanContent : item.Content;

                string badge = "";
                if (settings.enableRelationEffects && item.SpeakerPawn != null && item.RecipientPawn != null)
                {
                    badge = GetRelationshipPrefix(item.SpeakerPawn, item.RecipientPawn);
                }
                string cleanPawnName = StripTagsTrimmedCached(item.PawnName);
                string cleanRecipient = string.IsNullOrEmpty(item.RecipientName) ? "" : StripTagsTrimmedCached(item.RecipientName);

                // ABSOLUTE GUARDRAIL: never draw a self-pointing arrow in the history log window either.
                if (cleanRecipient == cleanPawnName) cleanRecipient = "";

                // v1.2.09 P2: per-row label cache — the "[A -> B]" display string, its measurement,
                // and the ready-to-draw rich-text labels are all pure functions of
                // (row name, recipient, badge, dimmed, current settings flags). Rebuild only on change.
                HistRowState h;
                if (!_histRowCwt.TryGetValue(item, out h))
                {
                    h = new HistRowState();
                    _histRowCwt.Add(item, h);
                }
                int hDim = isDimmed ? 1 : 0;
                bool hArrowOn = settings.showDirectionalArrowInHistory && !string.IsNullOrEmpty(cleanRecipient);
                if (h.NameRef != item.PawnName || h.RecipientRef != cleanRecipient || h.Badge != badge || h.DimFlags != hDim || h.DisplayName == null)
                {
                    h.NameRef = item.PawnName;
                    h.RecipientRef = cleanRecipient;
                    h.Badge = badge;
                    h.DimFlags = hDim;
                    h.DisplayName = hArrowOn ? $"[{badge}{cleanPawnName} -> {cleanRecipient}]" : $"[{cleanPawnName}]";
                    h.NameWidth = Text.CalcSize(h.DisplayName).x;
                    Color nameColorToDraw2 = isDimmed ? item.NameColor * 0.6f : item.NameColor;
                    nameColorToDraw2.a = isDimmed ? 0.3f : 1f;
                    Color vanillaColor2 = Color.white;
                    if (!isDimmed && item.SpeakerPawn != null) vanillaColor2 = PawnNameColorUtility.PawnNameColorOf(item.SpeakerPawn);
                    string nameHex2 = ToHtmlRgbCached(nameColorToDraw2);
                    string bracketHex2 = ToHtmlRgbCached(vanillaColor2);
                    if (hArrowOn)
                    {
                        bool hRecBold;
                        Color hRecColor = GetPawnCustomColor(item.RecipientPawn, cleanRecipient, out hRecBold);
                        if (isDimmed) hRecColor *= 0.6f;
                        string hRecHex = ToHtmlRgbCached(hRecColor);
                        string hRecInner = $"<color=#{hRecHex}>{cleanRecipient}</color>";
                        if (hRecBold) hRecInner = $"<b>{hRecInner}</b>";
                        h.RichArrow = $"<color=#{bracketHex2}>[</color><color=#{nameHex2}>{badge}{cleanPawnName}</color> <color=#{bracketHex2}>-></color> {hRecInner}<color=#{bracketHex2}>]</color>";
                        h.RichNoArrow = null;
                    }
                    else
                    {
                        h.RichNoArrow = $"<color=#{bracketHex2}>[</color><color=#{nameHex2}>{badge}{cleanPawnName}</color><color=#{bracketHex2}>]</color>";
                        h.RichArrow = null;
                    }
                }
                string displayNameStr = h.DisplayName;

                Vector2 nameSize = new Vector2(h.NameWidth, Text.LineHeightOf(GameFont.Small));
                float textWidth = viewWidth - (nameSize.x + 15f) - avatarSpace;

                Rect lineRect = new Rect(5f, curY, viewWidth, rowHeight);

                if (settings.showAvatarInHistory && item.SpeakerPawn != null && item.SpeakerPawn.SpawnedOrAnyParentSpawned)
                {
                    Rect avatarRect = new Rect(lineRect.x, lineRect.y, 24f, 24f);
                    try
                    {
                        // Render at 2x resolution so the cropped upper-body close-up still has enough
                        // pixels to look sharp inside the 24px avatar frame.
                        RenderTexture portrait = PortraitsCache.Get(item.SpeakerPawn, new Vector2(48f, 48f), Rot4.South);
                        if (portrait != null)
                        {
                            // Upper-body close-up: sample only the head/torso band of the full-body
                            // portrait instead of squeezing the whole body into the tiny frame.
                            // TexCoords are normalized (y measured from the texture BOTTOM).
                            Rect upperBodyCoords = new Rect(0f, 0.30f, 1f, 0.60f);
                            GUI.DrawTextureWithTexCoords(avatarRect, portrait, upperBodyCoords);
                        }
                    }
                    catch
                    {
                        Widgets.ThingIcon(avatarRect, item.SpeakerPawn);
                    }
                }

                float firstLineH = Mathf.Max(24f, Text.LineHeightOf(GameFont.Small));
                float nameH = settings.hangIndentHistory ? firstLineH : rowHeight;
                Rect nameRect = new Rect(lineRect.x + avatarSpace, lineRect.y, nameSize.x + 10f, nameH);
                GUI.color = Color.white;

                // v1.2.09 P2: draw the cached rich label (built in the fingerprint block above).
                Widgets.Label(nameRect, hArrowOn ? h.RichArrow : h.RichNoArrow);

                // 内容文本框
                GUI.color = isDimmed ? new Color(1f, 1f, 1f, 0.3f) : Color.white;
                if (settings.hangIndentHistory && i < _cachedRowHangFirst.Count && _cachedRowHangFirst[i] != null)
                {
                    string fl = _cachedRowHangFirst[i];
                    string rest = _cachedRowHangRest[i];
                    Rect firstRect = new Rect(nameRect.xMax, lineRect.y, textWidth, firstLineH);
                    Widgets.Label(firstRect, fl);

                    if (!string.IsNullOrEmpty(rest))
                    {
                        float restX = lineRect.x + avatarSpace;
                        float restW = Mathf.Max(40f, viewWidth - avatarSpace - 5f);
                        float restH = rowHeight - firstLineH;
                        Rect restRect = new Rect(restX, lineRect.y + firstLineH, restW, restH);
                        Widgets.Label(restRect, rest);
                    }
                }
                else
                {
                    Rect diagRect = new Rect(nameRect.xMax, lineRect.y, textWidth, rowHeight);
                    Widgets.Label(diagRect, contentToShow);
                }

                GUI.color = originalGuiColor;
            }
            Widgets.EndScrollView();

            listing.Gap(10f);
            listing.Label("<b>" + "RTDC_ExportPathSetting".Translate() + "</b>");
            string currentPath = string.IsNullOrEmpty(settings.customExportPath) ? GenFilePaths.SaveDataFolderPath : settings.customExportPath;
            Rect btnRowRect = listing.GetRect(30f);
            float btnWidth = (btnRowRect.width - 10f) / 2f;

            if (Widgets.ButtonText(new Rect(btnRowRect.x, btnRowRect.y, btnWidth, 30f), "RTDC_SetPath".Translate()))
            {
                Find.WindowStack.Add(new Dialog_Input("RTDC_SetPath".Translate(), "Path", currentPath, (val) => {
                    if (Directory.Exists(val)) settings.customExportPath = val; else Messages.Message("RTDC_PathInvalid".Translate(), MessageTypeDefOf.RejectInput, false);
                }));
            }
            if (Widgets.ButtonText(new Rect(btnRowRect.x + btnWidth + 10f, btnRowRect.y, btnWidth, 30f), "RTDC_OpenFolder".Translate()))
            {
                if (Directory.Exists(currentPath)) Application.OpenURL(currentPath); else Messages.Message("RTDC_PathInvalid".Translate(), MessageTypeDefOf.RejectInput, false);
            }

            listing.Gap(5f);
            Rect textRect = listing.GetRect(24f);
            GUI.color = Color.gray; Widgets.Label(textRect, "RTDC_CurrentPathLabel".Translate() + " " + currentPath); GUI.color = Color.white;
            if (listing.ButtonText("RTDC_ResetPath".Translate())) settings.customExportPath = "";

            listing.Gap(10f);
            listing.Label("<b>" + "RTDC_LogTools".Translate() + "</b>");
            Rect copyBtnRect2 = listing.GetRect(30f);
            float quarterWidth = width / 4f - 5f;
            if (Widgets.ButtonText(new Rect(copyBtnRect2.x, copyBtnRect2.y, quarterWidth, 30f), "RTDC_CopyPlain".Translate())) CopyChatLogToClipboard(false);
            if (Widgets.ButtonText(new Rect(copyBtnRect2.x + quarterWidth + 5f, copyBtnRect2.y, quarterWidth, 30f), "RTDC_CopyRich".Translate())) CopyChatLogToClipboard(true);
            if (Widgets.ButtonText(new Rect(copyBtnRect2.x + (quarterWidth + 5f) * 2, copyBtnRect2.y, quarterWidth, 30f), "RTDC_ExportTxt".Translate())) ExportChatLog(false);
            if (Widgets.ButtonText(new Rect(copyBtnRect2.x + (quarterWidth + 5f) * 3, copyBtnRect2.y, quarterWidth, 30f), "RTDC_ExportHtml".Translate())) ExportChatLog(true);
        }

        // ===== Settings page tab state (v1.2.04 redesign) =====
        // Four tabs group related toggles so players find any option in one screen
        // instead of scrolling a ~1600f single-column wall of checkboxes.
        private static string _settingsTab = "Overview";
        private static readonly string[] _settingsTabIds = { "Overview", "Display", "Colors", "Data" };

        private void DrawSettingsTabButton(Listing_Standard listing, string tabId)
        {
            bool selected = _settingsTab == tabId;
            string label = ("RTDC_Tab_" + tabId).Translate();
            Color prev = GUI.color;
            if (selected) GUI.color = new Color(0.75f, 0.85f, 1f);
            if (listing.ButtonText((selected ? "▶ " : "  ") + label))
                _settingsTab = tabId;
            GUI.color = prev;
        }

        private void DrawSettingsHeader(Listing_Standard listing, string subtitleKey)
        {
            Text.Font = GameFont.Medium;
            listing.Label("RTDC_SettingsTitle".Translate() + " v" + VersionString);
            Text.Font = GameFont.Small;
            GUI.color = new Color(0.6f, 0.7f, 0.85f, 0.9f);
            listing.Label(subtitleKey.Translate());
            GUI.color = Color.white;
            listing.GapLine(6f);
        }

        public override void DoSettingsWindowContents(Rect inRect)
        {
            if (settings == null) settings = GetSettings<DynamicColorSettings>();

            // Tab bar: 4 equal buttons across the top.
            float tabH = 32f;
            Rect tabBar = new Rect(inRect.x, inRect.y, inRect.width, tabH);
            float tabW = tabBar.width / _settingsTabIds.Length;
            for (int i = 0; i < _settingsTabIds.Length; i++)
            {
                string id = _settingsTabIds[i];
                bool sel = _settingsTab == id;
                Rect btn = new Rect(tabBar.x + tabW * i, tabBar.y, tabW - 2f, tabH);
                Color pc = GUI.color;
                if (sel) GUI.color = new Color(0.55f, 0.65f, 0.85f, 0.35f);
                Widgets.DrawBoxSolid(btn, sel ? new Color(0.45f, 0.55f, 0.75f, 0.35f) : new Color(0.2f, 0.2f, 0.2f, 0.35f));
                if (Widgets.ButtonInvisible(btn))
                {
                    _settingsTab = id;
                    _settingsContentHeight = 1350f; // re-measure on tab switch
                }
                if (sel) GUI.color = new Color(0.85f, 0.92f, 1f);
                Widgets.Label(new Rect(btn.x + 6f, btn.y, btn.width - 12f, btn.height), ("RTDC_Tab_" + id).Translate());
                GUI.color = pc;
            }

            // Content area below the tab bar.
            Rect content = new Rect(inRect.x, inRect.y + tabH + 6f, inRect.width, inRect.height - tabH - 6f);

            // Dynamic content height per tab (floor re-measured on switch).
            if (_settingsContentHeight < 200f) _settingsContentHeight = 800f;
            Rect viewRect = new Rect(0, 0, content.width - 16f, _settingsContentHeight);
            Widgets.BeginScrollView(content, ref mainScrollPosition, viewRect);

            Listing_Standard listing = new Listing_Standard();
            // CRITICAL: forbid the automatic column wrap (see v1.2.04 notes) — content must stay
            // in one vertical column inside the scroll view.
            listing.maxOneColumn = true;
            listing.Begin(viewRect);

            switch (_settingsTab)
            {
                case "Display": DrawSettingsTab_Display(listing); break;
                case "Colors": DrawSettingsTab_Colors(listing); break;
                case "Data": DrawSettingsTab_Data(listing); break;
                default: DrawSettingsTab_Overview(listing); break;
            }

            listing.End();

            // Record the real consumed height so the scroll range matches exactly.
            float consumed = listing.CurHeight;
            if (consumed > _settingsContentHeight + 0.5f || _settingsContentHeight - consumed > 50f)
                _settingsContentHeight = Mathf.Max(200f, consumed);

            Widgets.EndScrollView();
        }

        // ===== [TAB: Overview] =====
        // Master switches + the most frequently used toggles, one screen, no scroll needed.
        private void DrawSettingsTab_Overview(Listing_Standard listing)
        {
            DrawSettingsHeader(listing, "RTDC_Tab_OverviewDesc");

            // Master switches block (big impact, listed first)
            listing.Label("<b>" + "RTDC_Tab_OverviewCore".Translate() + "</b>");
            DrawTwoColumnCheckbox(listing,
                "RTDC_EnableMod".Translate(), ref settings.isGlobalEnabled, "RTDC_EnableModDesc".Translate(),
                "RTDC_EnableRimTalkNameColoring".Translate(), ref settings.enableRimTalkNameColoring, "RTDC_EnableRimTalkNameColoringDesc".Translate());
            DrawTwoColumnCheckbox(listing,
                "RTDC_EnableChatColoring".Translate(), ref settings.enableChatColoring, "RTDC_EnableChatColoringDesc".Translate(),
                "RTDC_EnableNativeBubbleSupport".Translate(), ref settings.enableNativeBubbleSupport, "RTDC_EnableNativeBubbleSupportDesc".Translate());

            // Bubbles detection row (retry button when the mod is absent)
            bool hasBubbles = hasBubblesMod;
            string bubbleLabel = hasBubbles ? "RTDC_EnableBubblesSync".Translate() : ("RTDC_BubblesNotDetected".Translate() + " (Click Retry)");
            Rect row3 = listing.GetRect(24f);
            if (hasBubbles)
            {
                Widgets.CheckboxLabeled(new Rect(row3.x, row3.y, row3.width / 2f - 5f, 24f), bubbleLabel, ref settings.enableBubblesSync);
                TooltipHandler.TipRegion(new Rect(row3.x, row3.y, row3.width / 2f - 5f, 24f), "RTDC_EnableBubblesSyncDesc".Translate());
            }
            else
            {
                if (Widgets.ButtonText(new Rect(row3.x, row3.y, row3.width / 2f - 5f, 24f), bubbleLabel)) TryPatchInteractionBubbles();
            }

            listing.GapLine(6f);

            // Quick links: history window + tab visibility
            listing.Label("<b>" + "RTDC_HistorySettings".Translate() + "</b>");
            listing.CheckboxLabeled("RTDC_ShowHistoryTab".Translate(), ref settings.showHistoryTab, "RTDC_ShowHistoryTabDesc".Translate());
            if (settings.showHistoryTab != DefDatabase<MainButtonDef>.GetNamed("RTDC_HistoryTab").buttonVisible) ApplyTabVisibility();

            listing.Gap(4f);
            if (listing.ButtonText("RTDC_OpenHistoryWindow".Translate(), "RTDC_OpenHistoryWindowDesc".Translate()))
            {
                Window existing = Find.WindowStack.WindowOfType<RimTalkHistoryWindow>();
                if (existing != null) existing.Close(); else Find.WindowStack.Add(new RimTalkHistoryWindow());
            }

            listing.GapLine(6f);

            // v1.2.08: perf diagnostics toggle (default OFF) — [RTDC Perf] log line every 5s.
            listing.CheckboxLabeled("RTDC_DebugGcMonitor".Translate(), ref settings.debugGcMonitor, "RTDC_DebugGcMonitorDesc".Translate());

            listing.GapLine(6f);
            Text.Font = GameFont.Tiny;
            GUI.color = new Color(0.5f, 0.5f, 0.5f, 0.8f);
            listing.Label("RTDC_ModVersionLabel".Translate(DynamicColorMod.VersionString));
            GUI.color = Color.white;
            Text.Font = GameFont.Small;
        }

        // ===== [TAB: Display] =====
        // Everything that changes WHERE/HOW text is laid out: arrows, badges, hanging indents.
        private void DrawSettingsTab_Display(Listing_Standard listing)
        {
            DrawSettingsHeader(listing, "RTDC_Tab_DisplayDesc");

            listing.Label("<b>" + "RTDC_Display_ArrowSection".Translate() + "</b>");
            listing.CheckboxLabeled("RTDC_ShowDirectionalArrow".Translate(), ref settings.showDirectionalArrow, "RTDC_ShowDirectionalArrowDesc".Translate());
            if (settings.showDirectionalArrow)
            {
                listing.CheckboxLabeled("    " + "RTDC_ShowDirectionalArrowVertical".Translate(), ref settings.showDirectionalArrowVertical,
                    "RTDC_ShowDirectionalArrowVerticalDesc".Translate());
            }
            listing.CheckboxLabeled("RTDC_ShowDirectionalArrowHistory".Translate(), ref settings.showDirectionalArrowInHistory,
                "RTDC_ShowDirectionalArrowHistoryDesc".Translate());
            listing.CheckboxLabeled("RTDC_EnableRelationEffects".Translate(), ref settings.enableRelationEffects, "RTDC_EnableRelationEffectsDesc".Translate());

            listing.GapLine(6f);
            listing.Label("<b>" + "RTDC_Display_IndentSection".Translate() + "</b>");
            listing.CheckboxLabeled("RTDC_HangIndentOverlay".Translate(), ref settings.hangIndentOverlay, "RTDC_HangIndentOverlayDesc".Translate());
            listing.CheckboxLabeled("RTDC_HangIndentHistory".Translate(), ref settings.hangIndentHistory, "RTDC_HangIndentHistoryDesc".Translate());

            listing.GapLine(6f);
            listing.Label("<b>" + "RTDC_HistorySettings".Translate() + "</b>");
            Rect rowH = listing.GetRect(24f);
            float halfH = rowH.width / 2f;
            Widgets.CheckboxLabeled(new Rect(rowH.x, rowH.y, halfH - 5f, 24f), "RTDC_AutoExportHistory".Translate(), ref settings.autoExportHistory);
            TooltipHandler.TipRegion(new Rect(rowH.x, rowH.y, halfH - 5f, 24f), "RTDC_AutoExportHistoryDesc".Translate());
            Widgets.CheckboxLabeled(new Rect(rowH.x + halfH, rowH.y, halfH - 5f, 24f), "RTDC_ShowAvatarInHistory".Translate(), ref settings.showAvatarInHistory);
        }

        // ===== [TAB: Colors] =====
        // Everything that changes WHICH color is applied: pawn rules, special text styles, brackets.
        private void DrawSettingsTab_Colors(Listing_Standard listing)
        {
            DrawSettingsHeader(listing, "RTDC_Tab_ColorsDesc");
            float halfW = listing.ColumnWidth / 2f;

            listing.Label("<b>" + "RTDC_ColorRules".Translate() + "</b>");
            DrawTwoColumnCheckbox(listing,
                "RTDC_EnableForPrisoners".Translate(), ref settings.enableForPrisoners, null,
                "RTDC_EnableForSlaves".Translate(), ref settings.enableForSlaves, null);
            DrawTwoColumnCheckbox(listing,
                "RTDC_EnableForGuests".Translate(), ref settings.enableForGuests, null,
                "RTDC_EnableForFriendlies".Translate(), ref settings.enableForFriendlies, null);

            Rect rowColor = listing.GetRect(24f);
            Widgets.CheckboxLabeled(new Rect(rowColor.x, rowColor.y, halfW - 5f, 24f), "RTDC_EnableForEnemies".Translate(), ref settings.enableForEnemies);
            Widgets.CheckboxLabeled(new Rect(rowColor.x + halfW, rowColor.y, halfW - 5f, 24f), "RTDC_EnableForNonHumans".Translate(), ref settings.enableForNonHumans);

            if (settings.enableForNonHumans)
            {
                Rect nhRow = listing.GetRect(24f);
                if (Widgets.ButtonText(new Rect(nhRow.x + halfW, nhRow.y, halfW - 35f, 24f), "RTDC_SelectNonHumanColor".Translate()))
                    Find.WindowStack.Add(new ColorPickerWindow(settings.nonHumanDefaultColor, DynamicColorSettings.DefaultNonHumanColor, "Non-Human", (c) => settings.nonHumanDefaultColor = c));
                Widgets.DrawBoxSolid(new Rect(nhRow.x + halfW + halfW - 30f, nhRow.y, 24f, 24f), settings.nonHumanDefaultColor);
            }

            listing.Gap(4f);
            DrawTwoColumnCheckbox(listing,
                "RTDC_UseFactionColor".Translate(), ref settings.useFactionColor, "RTDC_UseFactionColorDesc".Translate(),
                "RTDC_AutoFavColor".Translate(), ref settings.autoApplyFavColor, "RTDC_AutoFavColorDesc".Translate());
            if (settings.autoApplyFavColor)
                listing.CheckboxLabeled("  ↳ " + "RTDC_AutoApplyBold".Translate(), ref settings.autoApplyBold);

            settings.RebuildCache();

            listing.GapLine(6f);
            listing.Label("<b>" + "RTDC_StyleSettings".Translate() + "</b>");

            Rect stRow = listing.GetRect(24f);
            Widgets.CheckboxLabeled(new Rect(stRow.x, stRow.y, halfW - 5f, 24f), "RTDC_EnableSelfTalkColor".Translate(), ref settings.enableSelfTalkColor);
            if (settings.enableSelfTalkColor)
            {
                if (Widgets.ButtonText(new Rect(stRow.x + halfW, stRow.y, halfW - 35f, 24f), "RTDC_SelectSelfTalkColor".Translate()))
                    Find.WindowStack.Add(new ColorPickerWindow(settings.selfTalkColor, DynamicColorSettings.DefaultSelfTalkColor, "(* Action *)", (c) => settings.selfTalkColor = c));
                Widgets.DrawBoxSolid(new Rect(stRow.x + halfW + halfW - 30f, stRow.y, 24f, 24f), settings.selfTalkColor);

                listing.Gap(2f);
                DrawTwoColumnCheckbox(listing,
                    "RTDC_Bold".Translate(), ref settings.selfTalkBold, null,
                    "RTDC_SelfTalkItalic".Translate(), ref settings.selfTalkItalic, null);
            }

            listing.Gap(6f);
            Rect kmRow = listing.GetRect(24f);
            Widgets.CheckboxLabeled(new Rect(kmRow.x, kmRow.y, halfW - 5f, 24f), "RTDC_EnableKaomojiColoring".Translate(), ref settings.enableKaomojiColoring);
            if (settings.enableKaomojiColoring)
            {
                if (Widgets.ButtonText(new Rect(kmRow.x + halfW, kmRow.y, halfW - 35f, 24f), "RTDC_SelectKaomojiColor".Translate()))
                    Find.WindowStack.Add(new ColorPickerWindow(settings.kaomojiColor, DynamicColorSettings.DefaultKaomojiColor, "(>_<)", (c) => settings.kaomojiColor = c));
                Widgets.DrawBoxSolid(new Rect(kmRow.x + halfW + halfW - 30f, kmRow.y, 24f, 24f), settings.kaomojiColor);

                listing.Gap(2f);
                bool fakeVal = false;
                DrawTwoColumnCheckbox(listing,
                    "RTDC_Bold".Translate(), ref settings.kaomojiBold, null,
                    null, ref fakeVal, null);
            }

            listing.Gap(6f);
            DrawTwoColumnCheckbox(listing,
                "RTDC_EnableRainbow".Translate(), ref settings.enableRainbowEffect, "RTDC_EnableRainbowDesc".Translate(),
                "RTDC_EnableBW".Translate(), ref settings.enableBlackWhiteEffect, "RTDC_EnableBWDesc".Translate());

            // v1.2.12: coexistence switch for foreign dialogue colorizers, grouped with coloring.
            bool respectFake = false;
            DrawTwoColumnCheckbox(listing,
                "RTDC_RespectForeignRichText".Translate(), ref settings.respectForeignRichText, "RTDC_RespectForeignRichTextDesc".Translate(),
                null, ref respectFake, null);

            listing.GapLine(6f);
            listing.Label("<b>" + "RTDC_BracketStyleSettings".Translate() + "</b>");
            listing.Label("RTDC_BracketStyleDesc".Translate());
            listing.Gap(4f);

            Rect bsInputRow = listing.GetRect(26f);
            float bsFieldW = (bsInputRow.width - 90f) / 2f;
            inputOpenSymbolBuffer = Widgets.TextField(new Rect(bsInputRow.x, bsInputRow.y, bsFieldW, 26f), inputOpenSymbolBuffer ?? "");
            Widgets.Label(new Rect(bsInputRow.x + bsFieldW + 2f, bsInputRow.y, 16f, 26f), "~");
            inputCloseSymbolBuffer = Widgets.TextField(new Rect(bsInputRow.x + bsFieldW + 20f, bsInputRow.y, bsFieldW, 26f), inputCloseSymbolBuffer ?? "");
            if (Widgets.ButtonText(new Rect(bsInputRow.xMax - 60f, bsInputRow.y, 60f, 26f), "RTDC_Add".Translate()))
            {
                if (!string.IsNullOrEmpty(inputOpenSymbolBuffer) && !string.IsNullOrEmpty(inputCloseSymbolBuffer))
                {
                    settings.bracketStyleEntries.Add(new BracketStyleEntry(inputOpenSymbolBuffer, inputCloseSymbolBuffer, new Color(0.6f, 0.6f, 0.6f, 1f)));
                    inputOpenSymbolBuffer = "";
                    inputCloseSymbolBuffer = "";
                }
            }

            if (settings.bracketStyleEntries.Count > 0)
            {
                float bsListHeight = settings.bracketStyleEntries.Count * 28f;
                Rect bsListRect = listing.GetRect(Mathf.Min(bsListHeight, 200f));
                Widgets.DrawBoxSolid(bsListRect, new Color(0.1f, 0.1f, 0.1f, 0.2f));
                Widgets.DrawBox(bsListRect);

                Rect bsViewRect = new Rect(0, 0, bsListRect.width - 20f, bsListHeight);
                Widgets.BeginScrollView(bsListRect, ref bracketListScrollPos, bsViewRect);
                DrawBracketStyleList(settings.bracketStyleEntries, bsViewRect.width);
                Widgets.EndScrollView();
            }

            if (listing.ButtonText("RTDC_ClearBracketStyles".Translate()))
            {
                settings.bracketStyleEntries.Clear();
            }
        }

        // ===== [TAB: Data] =====
        // Name/keyword lists + danger-zone buttons, full width for comfortable editing.
        private void DrawSettingsTab_Data(Listing_Standard listing)
        {
            DrawSettingsHeader(listing, "RTDC_Tab_DataDesc");

            float dataHeight = 460f;
            Rect dataSectionRect = listing.GetRect(dataHeight);
            float gap = 10f;
            float colWidth = (dataSectionRect.width - gap) / 2f;
            Rect leftCol = new Rect(dataSectionRect.x, dataSectionRect.y, colWidth, dataSectionRect.height);
            Rect rightCol = new Rect(dataSectionRect.x + colWidth + gap, dataSectionRect.y, colWidth, dataSectionRect.height);
            DoNameManagementColumn(leftCol);
            DoKeywordManagementColumn(rightCol);

            if (listing.ButtonText("RTDC_ClearAll".Translate()))
            {
                settings.nameEntries.Clear(); settings.keywordEntries.Clear();
                settings.RebuildCache();
                Messages.Message("RTDC_Cleared".Translate(), MessageTypeDefOf.TaskCompletion, false);
            }

            // ===== [RECOMMENDED MOD] =====
            listing.Gap(6f);
            listing.GapLine();
            listing.Gap(2f);
            string recommendText = isChineseLanguage()
                ? $"<b>推荐模组: RimTuber 环主播</b>  — 点击打开创意工坊页"
                : $"<b>Recommended Mod: RimTuber 环主播</b>  — Click to open the Workshop page";
            if (listing.ButtonText(recommendText))
            {
                Application.OpenURL("https://steamcommunity.com/sharedfiles/filedetails/?id=3723552881");
            }
        }

        private void DoNameManagementColumn(Rect rect)
        {
            float curY = rect.y;
            Widgets.Label(new Rect(rect.x, curY, rect.width, 24f), "RTDC_ManageNames".Translate());
            curY += 28f;

            float btnW = 60f;
            float inputW = rect.width - btnW - 5f;
            inputNameBuffer = Widgets.TextField(new Rect(rect.x, curY, inputW, 26f), inputNameBuffer ?? "");
            if (Widgets.ButtonText(new Rect(rect.x + inputW + 5f, curY, btnW, 26f), "RTDC_Add".Translate()))
            { AddNewEntry(settings.nameEntries, inputNameBuffer); inputNameBuffer = ""; }
            curY += 30f;

            float actionBtnW = (rect.width - 5f) / 2f;
            if (Widgets.ButtonText(new Rect(rect.x, curY, actionBtnW, 26f), "RTDC_ImportColonists".Translate())) ImportAllPawns();
            if (Widgets.ButtonText(new Rect(rect.x + actionBtnW + 5f, curY, actionBtnW, 26f), "RTDC_ClearNames".Translate()))
            { settings.nameEntries.Clear(); settings.RebuildCache(); }
            curY += 30f;

            float listHeight = rect.height - (curY - rect.y);
            Rect outRect = new Rect(rect.x, curY, rect.width, listHeight);

            Widgets.DrawBoxSolid(outRect, new Color(0.1f, 0.1f, 0.1f, 0.2f));
            Widgets.DrawBox(outRect);

            float contentHeight = settings.nameEntries.Count * 28f;
            Rect viewRect = new Rect(0, 0, rect.width - 20f, contentHeight);

            Widgets.BeginScrollView(outRect, ref nameListScrollPos, viewRect);
            DrawCustomListContent(settings.nameEntries, viewRect.width, nameListScrollPos, outRect.height);
            Widgets.EndScrollView();
        }

        private void DoKeywordManagementColumn(Rect rect)
        {
            float curY = rect.y;
            Widgets.Label(new Rect(rect.x, curY, rect.width, 24f), "RTDC_ManageKeywords".Translate());
            curY += 28f;

            float btnW = 60f;
            float inputW = rect.width - btnW - 5f;
            inputKeywordBuffer = Widgets.TextField(new Rect(rect.x, curY, inputW, 26f), inputKeywordBuffer ?? "");
            if (Widgets.ButtonText(new Rect(rect.x + inputW + 5f, curY, btnW, 26f), "RTDC_Add".Translate()))
            { AddNewEntry(settings.keywordEntries, inputKeywordBuffer); inputKeywordBuffer = ""; }
            curY += 30f;

            curY += 30f;

            float listHeight = rect.height - (curY - rect.y);
            Rect outRect = new Rect(rect.x, curY, rect.width, listHeight);

            Widgets.DrawBoxSolid(outRect, new Color(0.1f, 0.1f, 0.1f, 0.2f));
            Widgets.DrawBox(outRect);

            float contentHeight = settings.keywordEntries.Count * 28f;
            Rect viewRect = new Rect(0, 0, rect.width - 20f, contentHeight);

            Widgets.BeginScrollView(outRect, ref keywordListScrollPos, viewRect);
            DrawCustomListContent(settings.keywordEntries, viewRect.width, keywordListScrollPos, outRect.height);
            Widgets.EndScrollView();
        }

        private void DrawBracketStyleList(List<BracketStyleEntry> entries, float width)
        {
            if (entries == null) return;
            List<BracketStyleEntry> toRemove = new List<BracketStyleEntry>();
            float curY = 0f;
            float rowHeight = 28f;
            float delW = 40f;
            float colorBoxW = 24f;
            float colorBtnW = 50f;
            float boldW = 24f;
            float italicW = 24f;
            float arrowW = 16f;
            float symbolW = (width - delW - colorBoxW - colorBtnW - boldW - italicW - arrowW - 25f) / 2f;

            for (int i = 0; i < entries.Count; i++)
            {
                if (curY + rowHeight < bracketListScrollPos.y || curY > bracketListScrollPos.y + 200f)
                {
                    curY += rowHeight;
                    continue;
                }

                BracketStyleEntry entry = entries[i];
                if (entry == null) continue;

                float curX = 0f;

                entry.openSymbol = Widgets.TextField(new Rect(curX, curY, symbolW, 24f), entry.openSymbol ?? "");
                curX += symbolW + 2f;

                Widgets.Label(new Rect(curX, curY, arrowW, 24f), "~");
                curX += arrowW + 2f;

                entry.closeSymbol = Widgets.TextField(new Rect(curX, curY, symbolW, 24f), entry.closeSymbol ?? "");
                curX += symbolW + 5f;

                if (Widgets.ButtonText(new Rect(curX, curY, colorBtnW, 24f), "Color"))
                {
                    Find.WindowStack.Add(new ColorPickerWindow(entry.color, Color.gray, $"{entry.openSymbol}..{entry.closeSymbol}", (c) => entry.color = c));
                }
                curX += colorBtnW + 2f;

                Widgets.DrawBoxSolid(new Rect(curX, curY, colorBoxW, 24f), entry.color);
                curX += colorBoxW + 5f;

                Widgets.Checkbox(new Vector2(curX, curY), ref entry.isBold);
                TooltipHandler.TipRegion(new Rect(curX, curY, boldW, 24f), "RTDC_Bold".Translate());
                curX += boldW + 3f;

                Widgets.Checkbox(new Vector2(curX, curY), ref entry.isItalic);
                TooltipHandler.TipRegion(new Rect(curX, curY, italicW, 24f), "RTDC_Italic".Translate());
                curX += italicW + 3f;

                if (Widgets.ButtonText(new Rect(curX, curY, delW, 24f), "Del"))
                    toRemove.Add(entry);

                curY += rowHeight;
            }

            foreach (var item in toRemove) entries.Remove(item);
        }

        private void DrawTwoColumnCheckbox(Listing_Standard listing, string label1, ref bool check1, string tip1, string label2, ref bool check2, string tip2)
        {
            Rect rect = listing.GetRect(24f);
            float colWidth = rect.width / 2f;
            if (label1 != null)
            {
                Rect left = new Rect(rect.x, rect.y, colWidth - 5f, 24f);
                Widgets.CheckboxLabeled(left, label1, ref check1);
                if (!string.IsNullOrEmpty(tip1)) TooltipHandler.TipRegion(left, tip1);
            }
            if (label2 != null)
            {
                Rect right = new Rect(rect.x + colWidth, rect.y, colWidth - 5f, 24f);
                Widgets.CheckboxLabeled(right, label2, ref check2);
                if (!string.IsNullOrEmpty(tip2)) TooltipHandler.TipRegion(right, tip2);
            }
        }

        private static void DrawCustomListContent(List<ColorEntry> entries, float width, Vector2 scrollPos, float viewHeight)
        {
            if (entries == null) return;
            List<ColorEntry> toRemove = new List<ColorEntry>();
            bool changed = false;
            float curY = 0f;
            float rowHeight = 28f;

            float delW = 40f;
            float boldW = 24f;
            float colorBoxW = 24f;
            float colorBtnW = 50f;
            float textW = width - delW - boldW - colorBoxW - colorBtnW - 15f;

            for (int i = 0; i < entries.Count; i++)
            {
                if (curY + rowHeight < scrollPos.y || curY > scrollPos.y + viewHeight)
                {
                    curY += rowHeight;
                    continue;
                }

                ColorEntry entry = entries[i];
                if (entry == null) continue;

                float curX = 0f;
                string newText = Widgets.TextField(new Rect(curX, curY, textW, 24f), entry.text);
                if (newText != entry.text) { entry.text = newText; changed = true; }
                curX += textW + 3f;

                if (Widgets.ButtonText(new Rect(curX, curY, colorBtnW, 24f), "Color"))
                {
                    Find.WindowStack.Add(new ColorPickerWindow(entry.color, Color.white, entry.text, (newColor) => {
                        entry.color = newColor;
            settings.RebuildCacheThrottled();
                    }));
                }
                curX += colorBtnW + 2f;
                Widgets.DrawBoxSolid(new Rect(curX, curY, colorBoxW, 24f), entry.color);
                curX += colorBoxW + 5f;

                Widgets.Checkbox(new Vector2(curX, curY), ref entry.isBold);
                TooltipHandler.TipRegion(new Rect(curX, curY, boldW, 24f), "RTDC_Bold".Translate());
                curX += boldW + 3f;

                if (Widgets.ButtonText(new Rect(curX, curY, delW, 24f), "Del"))
                { toRemove.Add(entry); changed = true; }

                curY += rowHeight;
            }

            foreach (var item in toRemove) entries.Remove(item);
            if (changed || toRemove.Count > 0) settings.RebuildCache();
        }

        public static void AddNewEntry(List<ColorEntry> list, string text)
        {
            if (string.IsNullOrEmpty(text) || list == null) return;
            foreach (var e in list) if (e != null && e.text == text) return;
            list.Add(new ColorEntry(text, Color.white));
            settings.RebuildCache();
        }

        public static void ImportAllPawns()
        {
            if (Current.Game == null || Current.Game.Maps == null) return;
            if (settings.nameEntries == null) settings.nameEntries = new List<ColorEntry>();
            List<Pawn> pawns = new List<Pawn>();
            foreach (Map map in Current.Game.Maps) { pawns.AddRange(map.mapPawns.AllPawnsSpawned.Where(p => p.RaceProps.Humanlike)); }
            int count = 0;
            foreach (var p in pawns)
            {
                if (p == null || p.Name == null) continue;
                string name = p.Name.ToStringShort;
                bool exists = false;
                foreach (var e in settings.nameEntries) if (e != null && e.text == name) exists = true;
                if (!exists) { settings.nameEntries.Add(new ColorEntry(name, Color.white)); count++; }
            }
            settings.RebuildCache();
            Messages.Message($"RTDC_ImportDone".Translate() + $" ({count})", MessageTypeDefOf.PositiveEvent, false);
        }

        public static void CopyChatLogToClipboard(bool richText)
        {
            GetExportTitles(out string _, out string pageHeader, out string subHeader);
            StringBuilder sb = new StringBuilder();
            sb.AppendLine(pageHeader);
            sb.AppendLine(subHeader);
            sb.AppendLine(new string('-', 30));

            List<LogItem> listToCopy = SessionHistory;
            if (filterPawnName != "All" && !filterDimMode) listToCopy = SessionHistory.Where(x => x.PawnName == filterPawnName).ToList();

            foreach (var msg in listToCopy)
            {
                string badge = "";
                if (settings.enableRelationEffects && msg.SpeakerPawn != null && msg.RecipientPawn != null)
                {
                    badge = GetRelationshipPrefix(msg.SpeakerPawn, msg.RecipientPawn);
                }
                string nameStr = (settings.showDirectionalArrowInHistory && !string.IsNullOrEmpty(msg.RecipientName))
                    ? $"{badge}{msg.PawnName} -> {msg.RecipientName}"
                    : msg.PawnName;

                if (richText) sb.AppendLine($"<b>{nameStr}:</b> {msg.Content}");
                else sb.AppendLine($"{nameStr}: {msg.OriginalContent}");
            }
            GUIUtility.systemCopyBuffer = sb.ToString();
            Messages.Message("RTDC_Copied".Translate(), MessageTypeDefOf.TaskCompletion, false);
        }

        public static void ExportChatLog(bool toHtml, bool silent = false)
        {
            if (SessionHistory.Count == 0)
            {
                if (!silent) Messages.Message("RTDC_NoLogFound".Translate(), MessageTypeDefOf.RejectInput, false);
                return;
            }
            try
            {
                if (!silent) Find.TickManager.Pause();
                GetExportTitles(out string tabTitle, out string pageHeader, out string subHeader);
                string timestamp = DateTime.Now.ToString("MM-dd_HH-mm-ss");
                string ext = toHtml ? "html" : "txt";
                string filename = $"RTDC Auto-{timestamp}.{ext}";
                string basePath = string.IsNullOrEmpty(settings.customExportPath) ? GenFilePaths.SaveDataFolderPath : settings.customExportPath;
                if (!Directory.Exists(basePath)) Directory.CreateDirectory(basePath);
                string path = Path.Combine(basePath, filename);
                StringBuilder sb = new StringBuilder();

                if (toHtml)
                {
                    sb.AppendLine("<!DOCTYPE html>");
                    sb.AppendLine("<html><head><meta charset='utf-8'>");
                    sb.AppendLine($"<title>{tabTitle}</title>");
                    sb.AppendLine("<style>");
                    sb.AppendLine("body { background-color: #222; color: #eee; font-family: sans-serif; padding: 20px; }");
                    sb.AppendLine(".msg { margin-bottom: 5px; transition: opacity 0.3s; }");
                    sb.AppendLine(".name { font-weight: bold; margin-right: 5px; }");
                    sb.AppendLine("h1, h2 { color: #fff; margin: 5px 0; }");
                    sb.AppendLine("h1 { font-size: 24px; }");
                    sb.AppendLine("h2 { font-size: 16px; color: #aaa; margin-bottom: 20px; border-bottom: 1px solid #444; padding-bottom: 10px; }");
                    sb.AppendLine(".toolbar { background: #333; padding: 10px; margin-bottom: 20px; border-radius: 5px; position: sticky; top: 0; z-index: 100; border-bottom: 2px solid #555; }");
                    sb.AppendLine("select, button { padding: 5px 10px; font-size: 14px; margin-right: 10px; background: #444; color: white; border: 1px solid #666; cursor: pointer; }");
                    sb.AppendLine(".dimmed { opacity: 0.2; }");
                    sb.AppendLine(".hidden { display: none; }");
                    sb.AppendLine("</style>");
                    sb.AppendLine("<script>");
                    sb.AppendLine("function applyFilter() {");
                    sb.AppendLine("  var selector = document.getElementById('pawnSelector');");
                    sb.AppendLine("  var modeSelector = document.getElementById('modeSelector');");
                    sb.AppendLine("  var selectedPawn = selector.value;");
                    sb.AppendLine("  var mode = modeSelector.value;");
                    sb.AppendLine("  var msgs = document.getElementsByClassName('msg');");
                    sb.AppendLine("  for (var i = 0; i < msgs.length; i++) {");
                    sb.AppendLine("    var div = msgs[i];");
                    sb.AppendLine("    var pawnName = div.getAttribute('data-pawn');");
                    sb.AppendLine("    div.classList.remove('dimmed', 'hidden');");
                    sb.AppendLine("    if (selectedPawn !== 'All' && pawnName !== selectedPawn) {");
                    sb.AppendLine("      if (mode === 'dim') div.classList.add('dimmed');");
                    sb.AppendLine("      else div.classList.add('hidden');");
                    sb.AppendLine("    }");
                    sb.AppendLine("  }");
                    sb.AppendLine("}");
                    sb.AppendLine("</script>");
                    sb.AppendLine("</head><body>");
                    sb.AppendLine($"<h1>{pageHeader}</h1>");
                    sb.AppendLine($"<h2>{subHeader}</h2>");

                    HashSet<string> names = new HashSet<string>();
                    foreach (var msg in SessionHistory) if (!string.IsNullOrEmpty(msg.PawnName)) names.Add(msg.PawnName);
                    var sortedNames = names.OrderBy(x => x).ToList();

                    sb.AppendLine("<div class='toolbar'>");
                    sb.AppendLine("<label>Filter: </label>");
                    sb.AppendLine("<select id='pawnSelector' onchange='applyFilter()'>");
                    sb.AppendLine("<option value='All'>All</option>");
                    foreach (var n in sortedNames) sb.AppendLine($"<option value='{n}'>{n}</option>");
                    sb.AppendLine("</select>");
                    sb.AppendLine("<label>Mode: </label>");
                    sb.AppendLine("<select id='modeSelector' onchange='applyFilter()'>");
                    sb.AppendLine("<option value='dim'>Dim Others / 暗化他人</option>");
                    sb.AppendLine("<option value='hide'>Hide Others / 隐藏他人</option>");
                    sb.AppendLine("</select>");
                    sb.AppendLine("</div>");

                    sb.AppendLine("<div id='log-container'>");
                    foreach (var msg in SessionHistory)
                    {
                        string badge = "";
                        if (settings.enableRelationEffects && msg.SpeakerPawn != null && msg.RecipientPawn != null)
                        {
                            badge = GetRelationshipPrefix(msg.SpeakerPawn, msg.RecipientPawn);
                        }

                        string nameHex = ToHtmlRgbCached(msg.NameColor);
                        string nameStyle = $"color: #{nameHex};";
                        if (msg.NameBold) nameStyle += " font-weight: bold;";
                        string contentHtml = msg.Content
                            .Replace("\n", "<br/>")
                            .Replace("<b>", "<strong>")
                            .Replace("</b>", "</strong>")
                            .Replace("<i>", "<em>")
                            .Replace("</i>", "</em>");
                        contentHtml = Regex.Replace(contentHtml, @"<color=#([0-9A-Fa-f]{6})>(.*?)</color>", "<span style='color:#$1'>$2</span>");

                        if (settings.showDirectionalArrowInHistory && !string.IsNullOrEmpty(msg.RecipientName))
                        {
                            Color vanillaColor = Color.white;
                            if (msg.SpeakerPawn != null) vanillaColor = PawnNameColorUtility.PawnNameColorOf(msg.SpeakerPawn);
                            string bracketHex = ToHtmlRgbCached(vanillaColor);

                            // Use the EXACT same custom color the history window uses (GetPawnCustomColor),
                            // not the vanilla pawn-name color — otherwise the recipient shows white in HTML.
                            bool isRecipientBold;
                            Color recipientColor = GetPawnCustomColor(msg.RecipientPawn, msg.RecipientName, out isRecipientBold);
                            string recipientHex = ToHtmlRgbCached(recipientColor);
                            string recipientStyle = $"color: #{recipientHex};";
                            if (isRecipientBold) recipientStyle += " font-weight: bold;";

                            sb.AppendLine($"<div class='msg' data-pawn='{msg.PawnName}'><span style='color: #{bracketHex}; font-weight: bold;'>[</span><span class='name' style='{nameStyle}'>{badge}{msg.PawnName}</span> <span style='color: #{bracketHex};'>-></span> <span style='{recipientStyle}'>{msg.RecipientName}</span><span style='color: #{bracketHex}; font-weight: bold;'>]</span>: {contentHtml}</div>");
                        }
                        else
                        {
                            sb.AppendLine($"<div class='msg' data-pawn='{msg.PawnName}'><span class='name' style='{nameStyle}'>[{msg.PawnName}]</span>: {contentHtml}</div>");
                        }
                    }
                    sb.AppendLine("</div>");
                    sb.AppendLine("</body></html>");
                }
                else
                {
                    sb.AppendLine(pageHeader);
                    sb.AppendLine(subHeader);
                    sb.AppendLine(new string('-', 50));
                    foreach (var msg in SessionHistory)
                    {
                        string badge = "";
                        if (settings.enableRelationEffects && msg.SpeakerPawn != null && msg.RecipientPawn != null)
                        {
                            badge = GetRelationshipPrefix(msg.SpeakerPawn, msg.RecipientPawn);
                        }
                        string nameStr = (settings.showDirectionalArrowInHistory && !string.IsNullOrEmpty(msg.RecipientName))
                            ? $"{badge}{msg.PawnName} -> {msg.RecipientName}"
                            : msg.PawnName;
                        sb.AppendLine($"[{nameStr}]: {msg.OriginalContent}");
                    }
                }
                File.WriteAllText(path, sb.ToString());
                if (silent) Messages.Message("RTDC_AutoExportMsg".Translate(filename), MessageTypeDefOf.PositiveEvent, false);
                else { Messages.Message("RTDC_ExportSuccess".Translate(filename), MessageTypeDefOf.TaskCompletion, false); Application.OpenURL(basePath); }
            }
            catch (Exception ex) { Log.Error($"[RimTalk DynamicColors] Export failed: {ex}"); if (!silent) Messages.Message("Error exporting log", MessageTypeDefOf.RejectInput, false); }
        }
    }

    public class MainButtonWorker_RimTalkHistory : MainButtonWorker
    {
        public override void Activate()
        {
            Window existing = Find.WindowStack.WindowOfType<RimTalkHistoryWindow>();
            if (existing != null) existing.Close(); else Find.WindowStack.Add(new RimTalkHistoryWindow());
        }
        public override void DoButton(Rect rect)
        {
            if (Event.current.type == EventType.MouseDown && Event.current.button == 1 && Mouse.IsOver(rect)) { Find.WindowStack.Add(new Dialog_ModSettings(DynamicColorMod.settings.Mod)); Event.current.Use(); return; }
            base.DoButton(rect);
        }
    }

    public class RimTalkHistoryWindow : Window
    {
        public RimTalkHistoryWindow() { this.doCloseX = true; this.forcePause = false; this.preventCameraMotion = false; this.draggable = true; this.resizeable = true; this.optionalTitle = "RTDC_HistoryTab".Translate(); }
        public override Vector2 InitialSize => new Vector2(600f, 800f);
        public override void DoWindowContents(Rect inRect)
        {
            Listing_Standard listing = new Listing_Standard();
            listing.Begin(inRect);
            float logViewHeight = inRect.height - 380f;
            if (logViewHeight < 200f) logViewHeight = 200f;
            DynamicColorMod.DrawHistoryArea(listing, inRect.width, logViewHeight);
            listing.End();
        }
    }

    public class Dialog_Input : Window
    {
        private string header; private string text; private Action<string> onConfirm;
        public Dialog_Input(string header, string placeholder, string initialText, Action<string> onConfirm) { this.header = header; this.text = initialText; this.onConfirm = onConfirm; this.doCloseX = true; this.absorbInputAroundWindow = true; }
        public override Vector2 InitialSize => new Vector2(400f, 200f);
        public override void DoWindowContents(Rect inRect) { Listing_Standard l = new Listing_Standard(); l.Begin(inRect); l.Label(header); l.Gap(); text = l.TextEntry(text); l.Gap(); if (l.ButtonText("OK")) { onConfirm?.Invoke(text); Close(); } l.End(); }
    }

    public class ColorPickerWindow : Window
    {
        private Color _tempColor;
        private Color _defaultColor;
        private string _previewText;
        private Action<Color> _onCommit;
        private static Texture2D _colorWheelTex;

        public ColorPickerWindow(Color initial, Color defaultColor, string text, Action<Color> onCommit)
        {
            this._tempColor = initial;
            this._defaultColor = defaultColor;
            this._previewText = string.IsNullOrEmpty(text) ? "Preview" : text;
            this._onCommit = onCommit;
            this.doCloseX = true;
            this.forcePause = true;
            this.absorbInputAroundWindow = true;
            this.closeOnClickedOutside = true;
        }

        public override Vector2 InitialSize => new Vector2(400f, 650f);

        public override void DoWindowContents(Rect inRect)
        {
            Listing_Standard listing = new Listing_Standard();
            listing.Begin(inRect);
            Text.Font = GameFont.Medium; listing.Label("RTDC_SelectColor".Translate()); Text.Font = GameFont.Small; listing.Gap();

            Rect wheelRect = listing.GetRect(200f);
            Rect centeredWheel = new Rect(wheelRect.x + (wheelRect.width - 180f) / 2f, wheelRect.y, 180f, 180f);
            DrawColorWheel(centeredWheel, ref _tempColor);
            listing.Gap(20f);

            DrawRGBSlider(listing, ref _tempColor.r, "R", Color.red);
            DrawRGBSlider(listing, ref _tempColor.g, "G", Color.green);
            DrawRGBSlider(listing, ref _tempColor.b, "B", Color.blue);
            DrawRGBSlider(listing, ref _tempColor.a, "RTDC_Alpha".Translate(), Color.gray);

            listing.Gap(20f);
            listing.Label("RTDC_Preview".Translate() + ":");
            Rect previewRect = listing.GetRect(60f); Widgets.DrawBoxSolid(previewRect, new Color(0.1f, 0.1f, 0.1f, 1f)); Widgets.DrawBox(previewRect);
            Color oldColor = GUI.color; GUI.color = _tempColor; Text.Font = GameFont.Medium; Text.Anchor = TextAnchor.MiddleCenter; Widgets.Label(previewRect, _previewText); Text.Anchor = TextAnchor.UpperLeft; Text.Font = GameFont.Small; GUI.color = oldColor;

            listing.Gap(20f);
            Rect btnRect = listing.GetRect(30f); float btnW = btnRect.width / 2f - 5f;

            if (Widgets.ButtonText(new Rect(btnRect.x, btnRect.y, btnW, 30f), "OK".Translate())) { _onCommit?.Invoke(_tempColor); Close(); }

            if (Widgets.ButtonText(new Rect(btnRect.x + btnW + 10f, btnRect.y, btnW, 30f), "RTDC_Reset".Translate()))
            {
                _tempColor = _defaultColor;
                GUI.FocusControl(null);
                SoundDefOf.Click.PlayOneShotOnCamera();
            }

            listing.End();
        }

        private void DrawRGBSlider(Listing_Standard listing, ref float colorComponent, string label, Color guideColor)
        {
            Rect rect = listing.GetRect(30f);
            Rect labelRect = new Rect(rect.x, rect.y, 100f, 30f);
            GUI.color = guideColor;
            Widgets.Label(labelRect, label);
            GUI.color = Color.white;
            Rect sliderRect = new Rect(rect.x + 80f, rect.y + 5f, 200f, 20f);

            colorComponent = GUI.HorizontalSlider(sliderRect, colorComponent, 0f, 1f);

            Rect inputRect = new Rect(rect.x + 290f, rect.y, 60f, 30f);
            int val = Mathf.RoundToInt(colorComponent * 255f);
            string buffer = val.ToString();
            Widgets.TextFieldNumeric(inputRect, ref val, ref buffer, 0f, 255f);
            colorComponent = val / 255f;
            listing.Gap(2f);
        }

        private void DrawColorWheel(Rect rect, ref Color currentColor)
        {
            if (_colorWheelTex == null || _colorWheelTex.width != (int)rect.width) _colorWheelTex = GenerateColorWheelTexture((int)rect.width);
            GUI.DrawTexture(rect, _colorWheelTex);

            if (Mouse.IsOver(rect) && (Event.current.type == EventType.MouseDown || Event.current.type == EventType.MouseDrag))
            {
                Vector2 mousePos = Event.current.mousePosition - rect.position;
                Vector2 center = new Vector2(rect.width / 2f, rect.height / 2f);
                float radius = rect.width / 2f;
                float dist = Vector2.Distance(mousePos, center);

                if (dist <= radius)
                {
                    float angle = Mathf.Atan2(-(mousePos.y - center.y), mousePos.x - center.x) * Mathf.Rad2Deg;
                    if (angle < 0) angle += 360f;
                    float currentAlpha = currentColor.a;
                    currentColor = Color.HSVToRGB(angle / 360f, dist / radius, 1f);
                    currentColor.a = currentAlpha;
                    Event.current.Use();
                }
            }
        }

        private static Texture2D GenerateColorWheelTexture(int size)
        {
            Texture2D tex = new Texture2D(size, size, TextureFormat.ARGB32, false);
            Color[] pixels = new Color[size * size];
            Vector2 center = new Vector2(size / 2f, size / 2f);
            float radius = size / 2f;

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    Vector2 current = new Vector2(x, y);
                    float dist = Vector2.Distance(current, center);
                    if (dist > radius)
                    {
                        pixels[y * size + x] = Color.clear;
                    }
                    else
                    {
                        float angle = Mathf.Atan2(current.y - center.y, current.x - center.x) * Mathf.Rad2Deg;
                        if (angle < 0) angle += 360f;
                        pixels[y * size + x] = Color.HSVToRGB(angle / 360f, dist / radius, 1f);
                    }
                }
            }
            tex.SetPixels(pixels);
            tex.Apply();
            return tex;
        }
    }

    [HarmonyPatch(typeof(PawnNameColorUtility), "PawnNameColorOf")]
    public static class Patch_PawnNameColorOf_ContextAware
    {
        [HarmonyPrefix]
        public static bool Prefix(Pawn pawn, ref Color __result)
        {
            if (DynamicColorMod.settings == null || !DynamicColorMod.settings.isGlobalEnabled || pawn == null) return true;
            bool inBubbleContext = DynamicColorMod.IsDrawingBubble && DynamicColorMod.lastBubbleFrame == Time.frameCount;
            if (!inBubbleContext) return true;
            bool allow = false;
            if (pawn.RaceProps.Humanlike) { if (pawn.IsPrisoner) allow = DynamicColorMod.settings.enableForPrisoners; else if (pawn.IsSlave) allow = DynamicColorMod.settings.enableForSlaves; else if (pawn.HostileTo(Faction.OfPlayer)) allow = DynamicColorMod.settings.enableForEnemies; else if (pawn.Faction != null && !pawn.Faction.IsPlayer) allow = DynamicColorMod.settings.enableForFriendlies; else if (pawn.Faction == null) allow = DynamicColorMod.settings.enableForGuests; else allow = true; } else { allow = DynamicColorMod.settings.enableForNonHumans; }
            if (!allow) return true;
            string pName = pawn.Name.ToStringShort;
            if (DynamicColorMod.settings.IsManualNameEntry(pName) && DynamicColorMod.settings.GetCombinedCache().TryGetValue(pName, out StyleData manualStyle)) { __result = manualStyle.color; return false; }
            if (DynamicColorMod.settings.autoApplyFavColor && pawn.RaceProps.Humanlike && pawn.story != null && pawn.story.favoriteColor != null) { __result = pawn.story.favoriteColor.color; return false; }
            if (DynamicColorMod.settings.useFactionColor && pawn.Faction != null) { __result = pawn.Faction.Color; return false; }
            if (!pawn.RaceProps.Humanlike && DynamicColorMod.settings.enableForNonHumans) { __result = DynamicColorMod.settings.nonHumanDefaultColor; return false; }
            if (DynamicColorMod.settings.GetCombinedCache().TryGetValue(pName, out StyleData kwStyle)) { __result = kwStyle.color; return false; }
            return true;
        }
    }

    public static class Patch_DrawMessageLog_Manual
    {
        private static readonly Regex RichTagRegex = new Regex("<.*?>", RegexOptions.Compiled);
        private static FieldInfo _cachedMessagesField;        private static FieldInfo _pawnNameField;
        private static FieldInfo _pawnInstField;
        private static FieldInfo _nameWidthField;
        private static FieldInfo _dialogueField;
        private static FieldInfo _lineHeightField;
        private static FieldInfo _isCacheDirtyField;
        private static MethodInfo _recalcMethod;
        private static FieldInfo _rawDialogueField;
        private static Type _rimTalkSettingsType;
        private static Type _settingsModType;
        private static MethodInfo _getModMethod;
        private static MethodInfo _getSettingsMethod;
        private static MethodInfo _getSettingsTMethod;
        private static FieldInfo _overlayFontSizeField;
        private static FieldInfo _playerNameField;
        private static string _cachedPlayerName;
        private static int _cachedPlayerNameFrame = -1;
        private static FieldInfo _speakerLabelField;
        private static FieldInfo _targetLabelField;
        private static FieldInfo _targetNameField;
        private static FieldInfo _speakerWidthField;
        private static FieldInfo _targetWidthField;
        private static FieldInfo _targetPawnInstField;
        private static FieldInfo _leftBracketWidthField;
        private static FieldInfo _directionWidthField;
        private static FieldInfo _rightBracketWidthField;

        // ===== v1.2.08 P1: per-row memo states (keyed weakly by the cache-line object) =====
        // MatchMemo: SessionHistory lookup is a 4-pass full scan per row per frame; the match only
        // changes when the row's RawDialogue/Dialogue text instance changes, so cache by reference.
        private class MatchMemo
        {
            public string RawDialogueRef; public string DialogueRef; public Pawn SpeakerRef;
            public LogItem Item; public bool NoMatch;
        }
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, MatchMemo> _matchCwt =
            new System.Runtime.CompilerServices.ConditionalWeakTable<object, MatchMemo>();
        // ColorizeMemo: remembers what we last wrote into the row's Dialogue field, so a stable row
        // short-circuits BEFORE any tag-stripping/sanitizing (which allocate full copies of the text).
        private class ColorizeMemo
        {
            public string DialogueRef;      // raw instance we read last time
            public string WrittenRef;       // colorized instance we wrote (or the raw itself)
            public int EffectKind;          // v1.2.10: speech-effect kind (0 none / 1 rainbow / 2 B&W) baked into WrittenRef
        }
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, ColorizeMemo> _colorizeCwt =
            new System.Runtime.CompilerServices.ConditionalWeakTable<object, ColorizeMemo>();

        // ===== v1.2.09 P2: whole-row fingerprint =====
        // A stable row skips EVERYTHING: strip/match/colorize/publish/width-sync/height-sync.
        // Re-validated at the end of a full recompute; CachedDirection re-published per frame.
        private class RowState
        {
            public bool Valid;
            public string RawNameRef;
            public string DialogueFieldRef;
            public Pawn SpeakerProbe;
            public int SettingsFlags;
            public float FontSize;
            public float RowWidth;
            public int TimeBucket;
            public int LastEffect;          // v1.2.10: speech-effect kind applied to this row (0/1/2) — effects live OUTSIDE the fingerprint
            public int LastEffBucket;       // v1.2.12: animation bucket for effect rows (rainbow 50ms / B&W 200ms) — skip whole row between ticks
            public OverlayDirectionInfo CachedDirection;
        }
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, RowState> _rowStateCwt =
            new System.Runtime.CompilerServices.ConditionalWeakTable<object, RowState>();

        // Layout-relevant settings packed into one comparable int: every flag that changes what the
        // row pipeline writes (labels, widths, heights, arrows). Toggle any of these -> rows recompute.
        internal static int CurrentLayoutFlags()
        {
            var s = DynamicColorMod.settings;
            int f = 0;
            if (s == null) return -1;
            if (s.isGlobalEnabled) f |= 1;
            if (s.enableChatColoring) f |= 2;
            if (s.enableRimTalkNameColoring) f |= 4;
            if (s.showDirectionalArrow) f |= 8;
            if (s.showDirectionalArrowVertical) f |= 16;
            if (s.enableRelationEffects) f |= 32;
            if (s.hangIndentOverlay) f |= 64;
            if (s.enableSelfTalkColor) f |= 128;
            if (s.enableKaomojiColoring) f |= 256;
            if (s.autoApplyFavColor) f |= 512;
            if (s.autoApplyBold) f |= 1024;
            if (s.useFactionColor) f |= 2048;
            if (s.enableForNonHumans) f |= 4096;
            if (s.enableForEnemies) f |= 8192;
            return f;
        }


        private static readonly Color AnnounceBgColor = new Color(0.8f, 0.5f, 0.0f, 0.18f);
        private static readonly Color AnnounceNameColor = new Color(1.0f, 0.78f, 0.2f);
        private static readonly Color AnnounceTextColor = new Color(1.0f, 0.92f, 0.65f);
        private static readonly Color UserNameColor = new Color(1.0f, 0.85f, 0.40f);
        private static readonly Color UserTextColor = new Color(0.98f, 0.93f, 0.78f);

        private static MethodInfo _drawParticipantsMethod;
        private static FieldInfo _conversationIdField;

        // ===== [OVERLAY DIRECTION MAP — RimTalk v1.4.4+ adaptation] =====
        // RimTalk v1.4.4 stopped populating TargetName/TargetLabel/DirectionWidth/TargetWidth in its
        // overlay cache (UpdateAndRecalculateCache sets them null/0 unconditionally, DrawParticipants
        // only draws "[A]"). Writing those fields back is dead code now — nobody consumes them.
        // Instead, Patch_DrawMessageLog_Manual resolves each cached message's true recipient from our
        // SessionHistory (first-hand data recorded at CreateInteraction time) and publishes it here,
        // per frame; Patch_RimTalkDrawParticipants reads this map and draws "[A -> B]" itself.
        public class OverlayDirectionInfo
        {
            public Pawn TargetPawn;
            public string TargetName;
            public string Badge;       // relationship prefix (♥ etc.), already colored-plain
            public string SpeakerHex;  // speaker custom color hex (from GetPawnCustomColor)
        }
        public static readonly System.Collections.Generic.Dictionary<object, OverlayDirectionInfo> FrameDirections =
            new System.Collections.Generic.Dictionary<object, OverlayDirectionInfo>();
        public static int FrameDirectionsFrame = -1;

        private static FieldInfo _showGroupColorsField;
        private static FieldInfo _isUserEnteredField;
        private static FieldInfo _talkTypeField;

        private static void SetStringFieldIfChanged(FieldInfo field, object msg, string value)
        {
            if (field == null) return;
            try
            {
                if (field.GetValue(msg) as string != value)
                    field.SetValue(msg, value);
            }
            catch { }
        }

        private static void SetFloatFieldIfChanged(FieldInfo field, object msg, float value)
        {
            if (field == null) return;
            try
            {
                if ((float)field.GetValue(msg) != value)
                    field.SetValue(msg, value);
            }
            catch { }
        }

        public static string GetRimTalkPlayerName()
        {
            int frame = Time.frameCount;
            if (_cachedPlayerNameFrame == frame) return _cachedPlayerName;
            _cachedPlayerNameFrame = frame;
            _cachedPlayerName = GetRimTalkPlayerNameImpl();
            return _cachedPlayerName;
        }

        private static string GetRimTalkPlayerNameImpl()
        {
            try
            {
                if (_rimTalkSettingsType == null) _rimTalkSettingsType = AccessTools.TypeByName("RimTalk.RimTalkSettings");
                if (_settingsModType == null) _settingsModType = AccessTools.TypeByName("RimTalk.Settings");
                if (_rimTalkSettingsType == null || _settingsModType == null) return null;

                if (_getModMethod == null)
                {
                    var lmmType = AccessTools.TypeByName("Verse.LoadedModManager");
                    _getModMethod = lmmType?.GetMethod("GetMod",
                        BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(Type) }, null);
                }

                object mod = _getModMethod?.Invoke(null, new object[] { _settingsModType });
                if (mod == null) return null;

                if (_getSettingsMethod == null)
                    _getSettingsMethod = _settingsModType.GetMethod("GetSettings");
                if (_getSettingsTMethod == null && _getSettingsMethod != null && _rimTalkSettingsType != null)
                    _getSettingsTMethod = _getSettingsMethod.MakeGenericMethod(_rimTalkSettingsType);
                object settingsInstance = _getSettingsTMethod?.Invoke(mod, null);
                if (settingsInstance == null) return null;

                if (_playerNameField == null)
                    _playerNameField = _rimTalkSettingsType.GetField("PlayerName",
                        BindingFlags.Public | BindingFlags.Instance);
                if (_playerNameField != null)
                    return _playerNameField.GetValue(settingsInstance) as string;
            }
            catch { }
            return null;
        }

        private static float _overlayFontSizeCache = -1f;
        private static int _overlayFontSizeFrame = -1;
        private static float GetOverlayFontSize()
        {
            // v1.2.08: per-frame cache (was: full reflection chain every call — object[] + boxing per frame).
            int frame = Time.frameCount;
            if (_overlayFontSizeFrame == frame) return _overlayFontSizeCache;
            _overlayFontSizeFrame = frame;
            _overlayFontSizeCache = GetOverlayFontSizeImpl();
            return _overlayFontSizeCache;
        }

        private static float GetOverlayFontSizeImpl()
        {
            try
            {
                if (_rimTalkSettingsType == null) _rimTalkSettingsType = AccessTools.TypeByName("RimTalk.RimTalkSettings");
                if (_settingsModType == null) _settingsModType = AccessTools.TypeByName("RimTalk.Settings");
                if (_rimTalkSettingsType == null || _settingsModType == null) return 13f;

                if (_getModMethod == null)
                {
                    var lmmType = AccessTools.TypeByName("Verse.LoadedModManager");
                    _getModMethod = lmmType?.GetMethod("GetMod",
                        BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(Type) }, null);
                }

                object mod = _getModMethod?.Invoke(null, new object[] { _settingsModType });
                if (mod == null) return 13f;

                if (_getSettingsMethod == null)
                    _getSettingsMethod = _settingsModType.GetMethod("GetSettings");
                if (_getSettingsTMethod == null && _getSettingsMethod != null && _rimTalkSettingsType != null)
                    _getSettingsTMethod = _getSettingsMethod.MakeGenericMethod(_rimTalkSettingsType);
                object settingsInstance = _getSettingsTMethod?.Invoke(mod, null);
                if (settingsInstance == null) return 13f;

                if (_overlayFontSizeField == null)
                    _overlayFontSizeField = _rimTalkSettingsType.GetField("OverlayFontSize",
                        BindingFlags.Public | BindingFlags.Instance);
                if (_overlayFontSizeField != null)
                    return (float)_overlayFontSizeField.GetValue(settingsInstance);
            }
            catch { }
            return 13f;
        }

        private static bool _showGroupColorsCache = true;
        private static int _showGroupColorsFrame = -1;
        private static bool GetOverlayShowGroupColors()
        {
            // v1.2.08: per-frame cache (same pattern as GetOverlayFontSize).
            int frame = Time.frameCount;
            if (_showGroupColorsFrame == frame) return _showGroupColorsCache;
            _showGroupColorsFrame = frame;
            _showGroupColorsCache = GetOverlayShowGroupColorsImpl();
            return _showGroupColorsCache;
        }

        private static bool GetOverlayShowGroupColorsImpl()
        {
            try
            {
                if (_rimTalkSettingsType == null) _rimTalkSettingsType = AccessTools.TypeByName("RimTalk.RimTalkSettings");
                if (_settingsModType == null) _settingsModType = AccessTools.TypeByName("RimTalk.Settings");
                if (_rimTalkSettingsType == null || _settingsModType == null) return true;

                if (_getModMethod == null)
                {
                    var lmmType = AccessTools.TypeByName("Verse.LoadedModManager");
                    _getModMethod = lmmType?.GetMethod("GetMod",
                        BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(Type) }, null);
                }

                object mod = _getModMethod?.Invoke(null, new object[] { _settingsModType });
                if (mod == null) return true;

                if (_getSettingsMethod == null)
                    _getSettingsMethod = _settingsModType.GetMethod("GetSettings");
                if (_getSettingsTMethod == null && _getSettingsMethod != null && _rimTalkSettingsType != null)
                    _getSettingsTMethod = _getSettingsMethod.MakeGenericMethod(_rimTalkSettingsType);
                object settingsInstance = _getSettingsTMethod?.Invoke(mod, null);
                if (settingsInstance == null) return true;

                if (_showGroupColorsField == null)
                    _showGroupColorsField = _rimTalkSettingsType.GetField("OverlayShowGroupColors",
                        BindingFlags.Public | BindingFlags.Instance);
                if (_showGroupColorsField != null)
                    return (bool)_showGroupColorsField.GetValue(settingsInstance);
            }
            catch { }
            return true;
        }

        public static bool Prefix(object __instance, Rect inRect)
        {
            DynamicColorMod.IsDrawingChatLog = true;
            DynamicColorMod.lastChatLogFrame = Time.frameCount;

            if (__instance != null)
            {
                try
                {
                    if (_isCacheDirtyField == null) _isCacheDirtyField = AccessTools.Field(__instance.GetType(), "_isCacheDirty");
                    if (_recalcMethod == null) _recalcMethod = AccessTools.Method(__instance.GetType(), "UpdateAndRecalculateCache");

                    if (_isCacheDirtyField != null && _recalcMethod != null)
                    {
                        bool isDirty = (bool)_isCacheDirtyField.GetValue(__instance);
                        if (isDirty)
                        {
                            // Trigger cache rebuild first, then we can modify the newly generated cache!
                            _recalcMethod.Invoke(__instance, null);
                            _isCacheDirtyField.SetValue(__instance, false);
                        }
                    }

                    if (_cachedMessagesField == null) _cachedMessagesField = AccessTools.Field(__instance.GetType(), "_cachedMessagesForLog");
                    if (_cachedMessagesField == null) return true;
                    var list = _cachedMessagesField.GetValue(__instance) as System.Collections.IList;
                    if (list != null)
                    {
                        // RimTalk calls DrawMessageLog(Rect inRect); Harmony injects the real content rect.
                        float contentWidth = Mathf.Max(60f, inRect.width);

                        // ===== MATCH RIMTALK'S RENDER FONT BEFORE MEASURING =====
                        // RimTalk's DrawMessageLog draws with GameFont.Small whose fontSize is
                        // overridden to settings.OverlayFontSize (user-adjustable). Our Prefix runs
                        // BEFORE that setup, so measuring with the current leftover font made the
                        // name width too small (multiline wrap after the "->" arrow). Force the
                        // identical font before all CalcSize/CalcHeight calls, then restore.
                        GameFont prevFont = Text.Font;
                        TextAnchor prevAnchor = Text.Anchor;
                        int prevSmallFontSize = Text.fontStyles[(int)GameFont.Small].fontSize;
                        Text.Font = GameFont.Small;
                        Text.fontStyles[(int)GameFont.Small].fontSize = (int)GetOverlayFontSize();
                        Text.Anchor = TextAnchor.UpperLeft;

                        // Player name is frame-stable: resolve ONCE per frame (cached by GetRimTalkPlayerName),
                        // used by both the guardrail below and GetPawnCustomColor's player-color branch.
                        string playerName = GetRimTalkPlayerName();

                        for (int i = 0; i < list.Count; i++)
                        {
                            var msg = list[i]; if (msg == null) continue; Type t = msg.GetType();
                            if (_pawnNameField == null) _pawnNameField = AccessTools.Field(t, "PawnName") ?? AccessTools.Field(t, "pawnName");
                            if (_pawnInstField == null) _pawnInstField = AccessTools.Field(t, "PawnInstance") ?? AccessTools.Field(t, "pawnInstance");
                            if (_nameWidthField == null) _nameWidthField = AccessTools.Field(t, "NameWidth") ?? AccessTools.Field(t, "nameWidth");
                            if (_dialogueField == null) _dialogueField = AccessTools.Field(t, "Dialogue") ?? AccessTools.Field(t, "dialogue");
                            if (_lineHeightField == null) _lineHeightField = AccessTools.Field(t, "LineHeight") ?? AccessTools.Field(t, "lineHeight");
                            // NEW-STYLE RimTalk fields (present since the segmented [A -> B] layout). When these
                            // exist, RimTalk draws participant segments itself — we only colorize labels.
                            if (_speakerLabelField == null) _speakerLabelField = AccessTools.Field(t, "SpeakerLabel") ?? AccessTools.Field(t, "speakerLabel");
                            if (_targetLabelField == null) _targetLabelField = AccessTools.Field(t, "TargetLabel") ?? AccessTools.Field(t, "targetLabel");
                if (_targetNameField == null) _targetNameField = AccessTools.Field(t, "TargetName") ?? AccessTools.Field(t, "targetName");
                            if (_speakerWidthField == null) _speakerWidthField = AccessTools.Field(t, "SpeakerWidth") ?? AccessTools.Field(t, "speakerWidth");
                            if (_targetWidthField == null) _targetWidthField = AccessTools.Field(t, "TargetWidth") ?? AccessTools.Field(t, "targetWidth");
                            if (_nameWidthField == null) _nameWidthField = AccessTools.Field(t, "NameWidth") ?? AccessTools.Field(t, "nameWidth");
                            if (_targetPawnInstField == null) _targetPawnInstField = AccessTools.Field(t, "TargetPawnInstance") ?? AccessTools.Field(t, "targetPawnInstance");
                            if (_leftBracketWidthField == null) _leftBracketWidthField = AccessTools.Field(t, "LeftBracketWidth") ?? AccessTools.Field(t, "leftBracketWidth");
                            if (_directionWidthField == null) _directionWidthField = AccessTools.Field(t, "DirectionWidth") ?? AccessTools.Field(t, "directionWidth");
                            if (_rightBracketWidthField == null) _rightBracketWidthField = AccessTools.Field(t, "RightBracketWidth") ?? AccessTools.Field(t, "rightBracketWidth");

                            string rawName = _pawnNameField.GetValue(msg) as string;
                            if (string.IsNullOrEmpty(rawName)) continue;

                            // ===== CRITICAL GUARD: skip rows we already processed (prevents infinite stacking!) =====
                            // v1.2.07 FIX (defect D): this string-sniffing guard used to run for NEW-STYLE
                            // rows too. PawnName is only written by the LEGACY path (we never touch it when
                            // SpeakerLabel exists), so a PawnName colored by ANY external source (another
                            // RimTalk addon, a translated overlay, a stale legacy write) made this row skip
                            // the width sync/publish FOREVER — the overlay then drew a full name against a
                            // too-small NameWidth (arrow/text overlap) until RimTalk happened to rebuild its
                            // cache (e.g. after toggling a setting), which is exactly the "toggle fixed it"
                            // behaviour players reported. Only LEGACY rows need the sniff.
                            if (_speakerLabelField == null && (rawName.Contains("<color=") || rawName.Contains("->")))
                            {
                                continue;
                            }

                            // ===== v1.2.09 P2: WHOLE-ROW FINGERPRINT SHORT-CIRCUIT =====
                            // On a stable frame NOTHING in this row's processing depends on anything but:
                            // the row's text instances (PawnName / Dialogue FIELD content), the speaker,
                            // our layout settings, the font size, the row width — plus slowly time-varying
                            // inputs (relations/opinions/favorite colors) covered by a 2s time bucket.
                            // When the fingerprint matches, every downstream product (colored labels,
                            // segment widths, floor widths, synced line heights, FrameDirections entry) is
                            // already sitting in the row's fields from the previous frame — skip it all.
                            int p2Bucket = (int)(Time.unscaledTime / 2f);
                            Pawn speakerProbe = _pawnInstField?.GetValue(msg) as Pawn;
                            // v1.2.10: speech-effect (rainbow/B&W) state lives OUTSIDE the fingerprint —
                            // drinking/eating or pill expiry must repaint the row without any text ref
                            // changing. 0=none, 1=rainbow (animated), 2=black&white wave (animated
                            // since v1.2.11) — both never short-circuit. Costs one small hediff scan
                            // per row per frame.
                            int p2Effect = DynamicColorMod.settings.enableChatColoring
                                ? DynamicColorMod.GetSpeechEffectKind(speakerProbe)
                                : 0;
                            // v1.2.12 perf: effect rows DO short-circuit within their animation tick
                            // window (rainbow 50ms / B&W 200ms). Previously they re-ran the whole row
                            // pipeline every frame — the reported "1fps with 葬爱家族" on RimWorld 1.7,
                            // whose IMGUI re-layouts rich text far more expensively than 1.6.
                            int p2EffBucket = p2Effect == 0 ? 0
                                : (int)(Time.unscaledTime / (p2Effect == 1
                                    ? DynamicColorMod.RainbowCacheUpdateInterval
                                    : DynamicColorMod.BlackWhiteCacheUpdateInterval));
                            RowState rs;
                            if (!_rowStateCwt.TryGetValue(msg, out rs))
                            {
                                rs = new RowState();
                                _rowStateCwt.Add(msg, rs);
                            }
                            if (rs.Valid
                                && ReferenceEquals(rs.RawNameRef, rawName)
                                && ReferenceEquals(rs.DialogueFieldRef, _dialogueField?.GetValue(msg))
                                && rs.SpeakerProbe == speakerProbe
                                && rs.SettingsFlags == CurrentLayoutFlags()
                                && rs.FontSize == GetOverlayFontSize()
                                && rs.RowWidth == inRect.width
                                && rs.TimeBucket == p2Bucket
                                && p2Effect == rs.LastEffect
                                && (p2Effect == 0 || p2EffBucket == rs.LastEffBucket)) // v1.2.12: animated rows now skip between their animation ticks
                            {
                                // STABLE ROW: re-publish the cached direction entry (the FrameDirections
                                // map is cleared per frame) and skip the whole recompute.
                                if (FrameDirectionsFrame != Time.frameCount) { FrameDirections.Clear(); FrameDirectionsFrame = Time.frameCount; }
                                if (rs.CachedDirection != null && DynamicColorMod.settings.showDirectionalArrow)
                                    FrameDirections[msg] = rs.CachedDirection;
                                DynamicColorMod.PerfCounter_Row(true);
                                continue;
                            }
                            DynamicColorMod.PerfCounter_Row(false);
                            rs.Valid = false; // recompute in progress; re-validated at row end

                            // Strip existing rich text tags to prevent nested tag corruption!
                            // v1.2.08: reference-keyed CWT memo — no regex/allocation on stable rows.
                            string cleanRawName = DynamicColorMod.StripTagsTrimmedCached(rawName);
                            if (string.IsNullOrEmpty(cleanRawName)) cleanRawName = rawName;

                            // Use PawnInstance first (always clean, never touched by us), not the cache name.
                            Pawn speaker = _pawnInstField?.GetValue(msg) as Pawn;
                            if (speaker == null) speaker = DynamicColorMod.FindPawnByName(cleanRawName);

                            string dialogue = _dialogueField?.GetValue(msg) as string;

                            // Find matched history item from SessionHistory (which has 100% accurate data)
                            // PRIMARY: RawDialogue exact match — CachedMessageLine.RawDialogue is the raw,
                            // never-colorized, never-truncated turn text (truncation only applies to the
                            // Dialogue field) and equals the OriginalContent we recorded, so this is
                            // deterministic even when several pawns chat simultaneously.
                            // SECONDARY: same exact match ignoring the speaker reference (covers cache
                            // PawnInstance resolution gaps).
                            // TERTIARY: Dialogue-based match (strip rich tags + bidirectional prefix
                            // tolerance ≥20 chars) for any residual formatting difference.
                            //
                            // v1.2.08 P1: the 4-pass scan runs only when the row's text references change.
                            // A matched item is remembered positively; a full miss is remembered as
                            // NoMatch (the row stays arrowless until its text changes — identical outcome
                            // to rescanning, since SessionHistory only APPENDS and the scan is
                            // last-first deterministic for the same input).
                            LogItem matchedItem = null;
                            string rawDialogueForMatch = null;
                            if (_rawDialogueField == null) _rawDialogueField = AccessTools.Field(t, "RawDialogue") ?? AccessTools.Field(t, "rawDialogue");
                            if (_rawDialogueField != null)
                                rawDialogueForMatch = _rawDialogueField.GetValue(msg) as string;

                            MatchMemo mm;
                            if (!_matchCwt.TryGetValue(msg, out mm))
                            {
                                mm = new MatchMemo();
                                _matchCwt.Add(msg, mm);
                            }
                            bool matchKeyStable = ReferenceEquals(mm.RawDialogueRef, rawDialogueForMatch)
                                && ReferenceEquals(mm.DialogueRef, dialogue)
                                && mm.SpeakerRef == speaker;
                            if (matchKeyStable)
                            {
                                DynamicColorMod.PerfCounter_Match(true);
                                matchedItem = mm.NoMatch ? null : mm.Item;
                                // fall through: skip both scan passes
                            }
                            else
                            {
                                DynamicColorMod.PerfCounter_Match(false);
                                if (!string.IsNullOrEmpty(rawDialogueForMatch))
                                {
                                    // pass 0: Raw exact + speaker | pass 1: Raw exact | pass 2: containment
                                    // (RawDialogue ↔ OriginalContent, both ≥20 chars) + speaker | pass 3:
                                    // containment. Containment covers continuation turns that wrap/extend the
                                    // recorded text (leading '。', trailing '？', tag placement variants).
                                    for (int pass = 0; pass < 4 && matchedItem == null; pass++)
                                    {
                                        bool requireSpeaker = pass == 0 || pass == 2;
                                        for (int h = DynamicColorMod.SessionHistory.Count - 1; h >= 0; h--)
                                        {
                                            var hist = DynamicColorMod.SessionHistory[h];
                                            if (hist == null) continue;
                                            string orig = hist.OriginalContent;
                                            if (string.IsNullOrEmpty(orig)) continue;
                                            if (requireSpeaker && hist.SpeakerPawn != speaker) continue;

                                            bool match;
                                            if (pass < 2)
                                            {
                                                match = orig == rawDialogueForMatch;
                                            }
                                            else
                                            {
                                                match = orig.Length >= 20 && rawDialogueForMatch.Length >= 20 &&
                                                    (rawDialogueForMatch.Contains(orig) || orig.Contains(rawDialogueForMatch));
                                            }
                                            if (match)
                                            {
                                                matchedItem = hist;
                                                break;
                                            }
                                        }
                                    }
                                }
                                if (matchedItem == null)
                                {
                                    // NOTE: our own colorization may already be applied on earlier frames, so
                                    // strip rich tags before comparing against the raw OriginalContent. RimTalk
                                    // can also TRUNCATE the newest cached line (FitDialogueToHeight adds a
                                    // trailing "…"), hence the bidirectional prefix tolerance (≥20 chars).
                                    string cleanDialogueForMatch = string.IsNullOrEmpty(dialogue) ? "" : DynamicColorMod.StripTagsTrimmedCached(dialogue);
                                    string cleanedDialogueNoEllipsis = cleanDialogueForMatch.TrimEnd('…', '.');
                                    for (int h = DynamicColorMod.SessionHistory.Count - 1; h >= 0; h--)
                                    {
                                        var hist = DynamicColorMod.SessionHistory[h];
                                        if (hist == null || hist.SpeakerPawn != speaker) continue;
                                        bool exact = hist.OriginalContent == cleanDialogueForMatch;
                                        bool prefixTolerant = cleanDialogueForMatch.Length >= 20 &&
                                            (hist.OriginalContent.StartsWith(cleanedDialogueNoEllipsis) ||
                                             cleanedDialogueNoEllipsis.StartsWith(hist.OriginalContent));
                                        if (exact || prefixTolerant)
                                        {
                                            matchedItem = hist;
                                            break;
                                        }
                                    }
                                }
                                mm.RawDialogueRef = rawDialogueForMatch;
                                mm.DialogueRef = dialogue;
                                mm.SpeakerRef = speaker;
                                mm.Item = matchedItem;
                                mm.NoMatch = matchedItem == null;
                            }

                            Pawn recipientPawn = null;
                            string recipientName = "";

                            // Adopt the matched recipient whenever it has a usable NAME — even when the
                            // recipient has no backing Pawn (the player "超凡智能" style names resolve to
                            // RecipientPawn == null but the name itself is 100% accurate).
                            // NO chronological guessing anymore: monologues and rows we could not match
                            // simply draw no arrow (accuracy over coverage — the previous "previous cache
                            // row's speaker" guess was the root cause of wrong directions whenever several
                            // pawns talked at once).
                            string cleanRecipientMatched = matchedItem == null ? "" :
                                string.IsNullOrEmpty(matchedItem.RecipientName) ? "" : DynamicColorMod.StripTagsTrimmedCached(matchedItem.RecipientName);
                            if (matchedItem != null &&
                                !string.IsNullOrEmpty(cleanRecipientMatched) &&
                                cleanRecipientMatched != cleanRawName)
                            {
                                recipientPawn = matchedItem.RecipientPawn;   // may be null (player)
                                recipientName = matchedItem.RecipientName;
                            }

                            // TEMP DIAG removed (v1.2.04): the SessionHistory match pipeline is now proven
                            // working (log evidence: noMatch=False with correct recipient); the missing arrows
                            // were caused by RimTalk v1.4.4 dropping TargetLabel/DirectionWidth from its cache.

                            // Clean recipient name as well
                            string cleanRecipientName = string.IsNullOrEmpty(recipientName) ? "" : DynamicColorMod.StripTagsTrimmedCached(recipientName);

                            // ABSOLUTE GUARDRAIL: prevent any self-pointing arrows [A -> A] from ever being drawn!
                            // Player names ("超凡智能") have no Pawn, so only compare name-vs-name when the
                            // speaker is also a player (speaker name matches the player name). Never kill a
                            // valid "colonist -> player" arrow.
                            bool speakerIsPlayer = !string.IsNullOrEmpty(playerName) && cleanRawName == playerName;
                            if (recipientPawn == speaker ||
                                (cleanRecipientName == cleanRawName && !speakerIsPlayer))
                            {
                                recipientPawn = null;
                                cleanRecipientName = "";
                            }

                            // ===== [PUBLISH DIRECTION MAP for Patch_RimTalkDrawParticipants] =====
                            // v1.4.4+: RimTalk's cache no longer carries target info, so we hand it over
                            // ourselves. Published every frame before DrawMessageLog's body draws rows.
                            if (FrameDirectionsFrame != Time.frameCount)
                            {
                                FrameDirections.Clear();
                                FrameDirectionsFrame = Time.frameCount;
                            }
                            // v1.2.05: only publish when the overlay arrow toggle is ON (the consumer
                            // re-checks too, but skipping here saves per-row color lookups every frame
                            // and keeps the map semantics = "directional rows exist").
                            // v1.2.09 P2: the entry object is cached on the RowState and REUSED (was: a
                            // fresh OverlayDirectionInfo allocated per row per frame).
                            if (DynamicColorMod.settings.showDirectionalArrow &&
                                (recipientPawn != null || !string.IsNullOrEmpty(cleanRecipientName)))
                            {
                                bool badgeOut;
                                Color speakCol = DynamicColorMod.GetPawnCustomColor(speaker, cleanRawName, out badgeOut);
                                if (rs.CachedDirection == null) rs.CachedDirection = new OverlayDirectionInfo();
                                rs.CachedDirection.TargetPawn = recipientPawn;
                                rs.CachedDirection.TargetName = cleanRecipientName;
                                rs.CachedDirection.Badge = (DynamicColorMod.settings.enableRelationEffects && speaker != null && recipientPawn != null)
                                    ? DynamicColorMod.GetRelationshipPrefix(speaker, recipientPawn)
                                    : "";
                                rs.CachedDirection.SpeakerHex = DynamicColorMod.ToHtmlRgbCached(speakCol);
                                FrameDirections[msg] = rs.CachedDirection;
                            }
                            else
                            {
                                rs.CachedDirection = null;
                            }

                            if (!DynamicColorMod.settings.isGlobalEnabled)
                            {
                                continue;
                            }

                            // Colorize dialogue directly in the cache!
                            // RimTalk v1.2.14 REMOVED its BuildFinalRichText hook (which used to pre-call our
                            // ColorizeString during cache build), and the raw response can now arrive with
                            // PARTIAL rich-text tags (e.g. AI-echoed <color> around （） from prompt-history
                            // feedback). The old "skip if tagged" guard left those rows half-colored
                            // (symptom: only （） tinted, 「」/kaomoji plain). Strip any existing tags first,
                            // then apply our full canonical coloring — idempotent, memo-cached for perf.
                            //
                            // v1.2.08 P1: SHORT-CIRCUIT BEFORE ANY ALLOCATION. We remember (per row object)
                            // the raw instance we read and the colorized instance we wrote. Same raw instance
                            // next frame → the field already holds exactly what we would recompute → skip
                            // the strip+sanitize+colorize pipeline entirely (zero copies of the full text).
                            string colorizedDialogue = dialogue;
                            if (DynamicColorMod.settings.enableChatColoring && !string.IsNullOrEmpty(dialogue))
                            {
                                // v1.2.12: resolve the render effect INLINE from the row's own resolved
                                // speaker instead of trusting the CurrentProcessingPawn static chain:
                                // B&W colored fine in bubbles but degraded to plain keyword coloring
                                // here, so the pill row never showed its effect. p2Effect (probe-based)
                                // is reused when non-zero; when the PawnInstance field is missing we
                                // re-check against the name-resolved speaker.
                                int effColor = p2Effect;
                                if (effColor == 0 && speaker != null)
                                    effColor = DynamicColorMod.GetSpeechEffectKind(speaker);
                                if (effColor != 0)
                                    DynamicColorMod.DiagThrottled("ovleff", 60f,
                                        "悬浮窗特效: speaker=" + (speaker?.LabelShortCap ?? "null") +
                                        " probe=" + (speakerProbe?.LabelShortCap ?? "null") +
                                        " eff=" + effColor + " len=" + dialogue.Length);

                                Pawn prevProcessingPawn = DynamicColorMod.CurrentProcessingPawn;
                                if (speaker != null) DynamicColorMod.CurrentProcessingPawn = speaker;

                                ColorizeMemo cm;
                                if (!_colorizeCwt.TryGetValue(msg, out cm))
                                {
                                    cm = new ColorizeMemo();
                                    _colorizeCwt.Add(msg, cm);
                                }
                                // v1.2.10: skip only when the effect kind is unchanged too (0<->1/2
                                // transitions must re-run); kinds 1 & 2 (rainbow, B&W wave, v1.2.11)
                                // animate and are NEVER stable.
                                if (cm.EffectKind == effColor && effColor == 0
                                    && ReferenceEquals(cm.DialogueRef, dialogue) && cm.WrittenRef != null
                                    && ReferenceEquals(_dialogueField.GetValue(msg), cm.WrittenRef))
                                {
                                    colorizedDialogue = cm.WrittenRef; // stable row: nothing to do
                                }
                                else
                                {
                                    // v1.2.06: after stripping whole tags, ALSO remove broken remnants
                                    // (dangling "<color=#0555FF", orphan "0555FFF>") so half-tags can't
                                    // leak as visible hex text through any downstream path.
                                    // v1.2.12 coexistence mode: when "respect foreign rich text" is ON and
                                    // this is a plain row whose text already carries well-formed rich tags
                                    // (written by another colorizer), keep them — only sanitize broken
                                    // remnants and skip our keyword re-coloring, which would wrap tags in
                                    // nested <color> whose inner value wins (white-on-color collisions).
                                    // Effect rows are unaffected: rainbow/B&W are covering visuals that
                                    // legitimately replace everything.
                                    bool foreignKept = false;
                                    string plainDialogue;
                                    if (effColor == 0 && DynamicColorMod.settings.respectForeignRichText
                                        && (dialogue.Contains("<color=") || dialogue.Contains("<b>") || dialogue.Contains("<i>")))
                                    {
                                        plainDialogue = DynamicColorMod.SanitizeBrokenTags(dialogue);
                                        foreignKept = true;
                                    }
                                    else if (dialogue.IndexOf('<') >= 0)
                                    {
                                        plainDialogue = DynamicColorMod.SanitizeBrokenTags(DynamicColorMod.StripTagsCached(dialogue));
                                    }
                                    else
                                    {
                                        plainDialogue = DynamicColorMod.SanitizeBrokenTags(dialogue);
                                    }
                                    // v1.2.12: effect rows render DIRECTLY (both renderers self-throttle
                                    // and need no pawn context); only plain rows go through the memoized
                                    // keyword pipeline. In coexistence mode plain rows keep foreign tags
                                    // verbatim (sanitize is idempotent, so steady rows hit the memo again).
                                    if (effColor == 1) colorizedDialogue = DynamicColorMod.GenerateRainbowText(plainDialogue);
                                    else if (effColor == 2) colorizedDialogue = DynamicColorMod.GenerateBlackWhiteText(plainDialogue);
                                    else if (foreignKept) colorizedDialogue = plainDialogue;
                                    else colorizedDialogue = DynamicColorMod.ColorizeStringCached(plainDialogue);
                                    if (colorizedDialogue != dialogue)
                                    {
                                        _dialogueField.SetValue(msg, colorizedDialogue);
                                    }
                                    cm.DialogueRef = dialogue;
                                    cm.WrittenRef = colorizedDialogue;
                                    cm.EffectKind = effColor;
                                }
                                DynamicColorMod.CurrentProcessingPawn = prevProcessingPawn;
                            }

                            float nameWidth = 40f;
                            if (DynamicColorMod.settings.enableRimTalkNameColoring)
                            {
                                bool isSpeakerBold;
                                Color nameColor = DynamicColorMod.GetPawnCustomColor(speaker, cleanRawName, out isSpeakerBold);
                                string nameHex = DynamicColorMod.ToHtmlRgbCached(nameColor);

                                if (DynamicColorMod.settings.showDirectionalArrow && !string.IsNullOrEmpty(cleanRecipientName))
                                {
                                    string badge = "";
                                    if (DynamicColorMod.settings.enableRelationEffects && speaker != null)
                                    {
                                        badge = DynamicColorMod.GetRelationshipPrefix(speaker, recipientPawn);
                                    }

                                    Color vanillaColor = Color.white;
                                    if (speaker != null) vanillaColor = PawnNameColorUtility.PawnNameColorOf(speaker);
                                    string bracketHex = DynamicColorMod.ToHtmlRgbCached(vanillaColor);

                                    bool isRecipientBold;
                                    Color recipientColor = DynamicColorMod.GetPawnCustomColor(recipientPawn, cleanRecipientName, out isRecipientBold);
                                    string recipientHex = DynamicColorMod.ToHtmlRgbCached(recipientColor);

// NEW-STYLE (RimTalk with SpeakerLabel/TargetLabel): since v1.4.4 RimTalk's DrawParticipants
                                    // only draws "[A]" — the arrow/target rendering is entirely OURS (via the
                                    // FrameDirections map published above + Patch_RimTalkDrawParticipants).
                                    // Here we only colorize the SpeakerLabel (DrawParticipants draws it through
                                    // UIUtil.DrawClickablePawnName) and keep NameWidth/LineHeight consistent
                                    // with what our renderer will actually draw, so the dialogue column starts
                                    // at the right x and never overlaps.
                                    if (_speakerLabelField != null)
                                    {
                                        // v1.2.06: honor the speaker's own bold flag (was fetched but never
                                        // applied — target B got <b> while speaker A stayed regular).
                                        string coloredSpeaker = $"<color=#{nameHex}>{badge}{cleanRawName}</color>";
                                        if (isSpeakerBold) coloredSpeaker = $"<b>{coloredSpeaker}</b>";
                                        SetStringFieldIfChanged(_speakerLabelField, msg, coloredSpeaker);

                                        // --- Keep the width fields in sync with OUR [A -> B] renderer ---
                                        // v1.2.07: BOLD-AWARE measurement. The names render with <b> tags when
                                        // their entries are bold (manual entry bold / favorite-color auto bold),
                                        // and bold glyphs are wider than the regular ones CalcSize reports.
                                        // Measuring plain text under-measured bold names -> dialogue overlapped
                                        // the bold target name. Measure with the real weight + a 2px pad.
                                        float badgeW = string.IsNullOrEmpty(badge) ? 0f : DynamicColorMod.MeasureTextWidth(badge, false);
                                        float speakerW = DynamicColorMod.MeasureTextWidth(cleanRawName, isSpeakerBold) + DynamicColorMod.SegmentSafetyPad;
                                        float targetW = DynamicColorMod.MeasureTextWidth(cleanRecipientName, isRecipientBold) + DynamicColorMod.SegmentSafetyPad;
                                        float arrowW = DynamicColorMod.WArrowSpaced + DynamicColorMod.SegmentSafetyPad;
                                        float leftBW = _leftBracketWidthField != null ? (float)_leftBracketWidthField.GetValue(msg) : 0f;
                                        if (leftBW <= 0f) leftBW = DynamicColorMod.WLeftBracket;
                                        leftBW += DynamicColorMod.SegmentSafetyPad;
                                        float rightBW = _rightBracketWidthField != null ? (float)_rightBracketWidthField.GetValue(msg) : 0f;
                                        if (rightBW <= 0f) rightBW = DynamicColorMod.WRightBracket;
                                        rightBW += DynamicColorMod.SegmentSafetyPad;

                                        if (DynamicColorMod.settings.showDirectionalArrowVertical)
                                        {
                                            // line1 "[A]" / line2 "A -> [B]"; NameWidth = widest line.
                                            float line1W = leftBW + speakerW + badgeW + rightBW;
                                            float line2W = arrowW + leftBW + targetW + rightBW;
                                            float widest = Mathf.Max(line1W, line2W);
                                            if (_speakerWidthField != null) SetFloatFieldIfChanged(_speakerWidthField, msg, speakerW + badgeW);
                                            if (_targetWidthField != null) SetFloatFieldIfChanged(_targetWidthField, msg, targetW);
                                            if (_nameWidthField != null)
                                                SetFloatFieldIfChanged(_nameWidthField, msg, Mathf.Max((float)_nameWidthField.GetValue(msg), widest));
                                            if (_lineHeightField != null)
                                                SetFloatFieldIfChanged(_lineHeightField, msg, Mathf.Max((float)_lineHeightField.GetValue(msg), Text.LineHeightOf(GameFont.Small) * 2f + 2f));
                                        }
                                        else
                                        {
                                            // HORIZONTAL single line "[A -> B]": NameWidth must cover the whole
                                            // segment chain so RimTalk's dialogue rect starts after it.
                                            float segmentTotal = leftBW + speakerW + badgeW + arrowW + targetW + rightBW;
                                            if (_speakerWidthField != null) SetFloatFieldIfChanged(_speakerWidthField, msg, speakerW + badgeW);
                                            if (_targetWidthField != null) SetFloatFieldIfChanged(_targetWidthField, msg, targetW);
                                            if (_directionWidthField != null) SetFloatFieldIfChanged(_directionWidthField, msg, arrowW);
                                            if (_nameWidthField != null)
                                                SetFloatFieldIfChanged(_nameWidthField, msg, Mathf.Max((float)_nameWidthField.GetValue(msg), segmentTotal));
                                        }

                                        // TargetPawnInstance: keep for click-to-jump when our renderer reads the
                                        // FrameDirections map (it carries its own copy, but restore the cache field
                                        // too so legacy code paths / other addons stay consistent).
                                        if (_targetPawnInstField != null && recipientPawn != null)
                                        {
                                            try
                                            {
                                                if (_targetPawnInstField.GetValue(msg) as Pawn != recipientPawn)
                                                    _targetPawnInstField.SetValue(msg, recipientPawn);
                                            }
                                            catch { }
                                        }
                                    }
                                    else
                                    {
                                        // LEGACY RimTalk: draws the whole PawnName in one rect.
                                        // v1.2.06: bold each name independently via its own flag.
                                        string speakerPart = $"<color=#{nameHex}>{badge}{cleanRawName}</color>";
                                        if (isSpeakerBold) speakerPart = $"<b>{speakerPart}</b>";
                                        string targetPart = $"<color=#{recipientHex}>{cleanRecipientName}</color>";
                                        if (isRecipientBold) targetPart = $"<b>{targetPart}</b>";
                                        string formattedDisplayName = $"{speakerPart} <color=#{bracketHex}>-></color> {targetPart}";
                                        string plainDisplayName = $"[{badge}{cleanRawName} -> {cleanRecipientName}]";

                                        SetStringFieldIfChanged(_pawnNameField, msg, formattedDisplayName);

                                        if (_nameWidthField != null)
                                        {
                                            nameWidth = Text.CalcSize(plainDisplayName).x + 2f;
                                            SetFloatFieldIfChanged(_nameWidthField, msg, nameWidth);
                                        }
                                    }
                                }
else
                                {
                                    // Mod arrow is OFF → do NOT draw our own arrow/target, but STILL color the
                                    // speaker name (never leave it white). RimTalk keeps drawing ITS native
                                    // directional display (accurate even for animals); we only ensure the name
                                    // is tinted. Legacy RimTalk (no SpeakerLabel) gets a colored PawnName.
                                    if (_speakerLabelField != null)
                                    {
                                        // NEW-STYLE: color the speaker label ONLY (no arrow, no target). RimTalk
                                        // draws its own native arrow + target using our tinted speaker name.
                                        // v1.2.06: apply the speaker bold flag here too.
                                        string coloredSpeaker = $"<color=#{nameHex}>{cleanRawName}</color>";
                                        if (isSpeakerBold) coloredSpeaker = $"<b>{coloredSpeaker}</b>";
                                        SetStringFieldIfChanged(_speakerLabelField, msg, coloredSpeaker);

                                        // v1.2.07 FIX (defect B): monologue / unmatched rows render the FULL
                                        // colored name ourselves, while RimTalk's cached NameWidth measured a
                                        // CLAMPED label ("long name..."). With long names the cached value is
                                        // narrower than the name we draw, so the dialogue text pressed onto it.
                                        // Give NameWidth a floor of "[" + full name + "]".
                                        if (_nameWidthField != null)
                                        {
                                            float mLB = _leftBracketWidthField != null ? (float)_leftBracketWidthField.GetValue(msg) : 0f;
                                            if (mLB <= 0f) mLB = DynamicColorMod.WLeftBracket;
                                            mLB += DynamicColorMod.SegmentSafetyPad;
                                            float mRB = _rightBracketWidthField != null ? (float)_rightBracketWidthField.GetValue(msg) : 0f;
                                            if (mRB <= 0f) mRB = DynamicColorMod.WRightBracket;
                                            mRB += DynamicColorMod.SegmentSafetyPad;
                                            float mNameW = DynamicColorMod.MeasureTextWidth(cleanRawName, isSpeakerBold) + DynamicColorMod.SegmentSafetyPad;
                                            SetFloatFieldIfChanged(_nameWidthField, msg, Mathf.Max((float)_nameWidthField.GetValue(msg), mLB + mNameW + mRB));
                                        }
                                    }
                                    else
                                    {
                                        // LEGACY: write the whole PawnName + NameWidth.
                                        string formattedDisplayName = $"<color=#{nameHex}>{cleanRawName}</color>";
                                        if (isSpeakerBold) formattedDisplayName = $"<b>{formattedDisplayName}</b>";
                                        string plainDisplayName = $"[{cleanRawName}]" ;

                                        SetStringFieldIfChanged(_pawnNameField, msg, formattedDisplayName);

                                        if (_nameWidthField != null)
                                        {
                                            nameWidth = Text.CalcSize(plainDisplayName).x + 2f;
                                            SetFloatFieldIfChanged(_nameWidthField, msg, nameWidth);
                                        }
                                    }
                                }
                            }
                            else
                            {
                                // v1.2.07 FIX (defect A): width sync must NOT depend on name coloring.
                                // Arrow data is published independently (showDirectionalArrow), so with
                                // "RimTalk name coloring" OFF we still draw [A -> B] — and NameWidth must
                                // cover it, otherwise RimTalk's dialogue text starts inside the arrow/target.
                                // (Also covers monologue rows: floor = "[" + full name + "]".)
                                if (_speakerLabelField != null && _nameWidthField != null)
                                {
                                    bool offSpeakerBold;
                                    DynamicColorMod.GetPawnCustomColor(speaker, cleanRawName, out offSpeakerBold);
                                    bool offTargetBold;
                                    DynamicColorMod.GetPawnCustomColor(recipientPawn, cleanRecipientName, out offTargetBold);
                                    string offBadge = (DynamicColorMod.settings.enableRelationEffects && speaker != null)
                                        ? DynamicColorMod.GetRelationshipPrefix(speaker, recipientPawn) : "";
                                    float offBadgeW = string.IsNullOrEmpty(offBadge) ? 0f : DynamicColorMod.MeasureTextWidth(offBadge, false);
                                    float offSpeakerW = DynamicColorMod.MeasureTextWidth(cleanRawName, offSpeakerBold) + DynamicColorMod.SegmentSafetyPad;
                                    float offTargetW = DynamicColorMod.MeasureTextWidth(cleanRecipientName, offTargetBold) + DynamicColorMod.SegmentSafetyPad;
                                    float offArrowW = DynamicColorMod.WArrowSpaced + DynamicColorMod.SegmentSafetyPad;
                                    float offLB = _leftBracketWidthField != null ? (float)_leftBracketWidthField.GetValue(msg) : 0f;
                                    if (offLB <= 0f) offLB = DynamicColorMod.WLeftBracket;
                                    offLB += DynamicColorMod.SegmentSafetyPad;
                                    float offRB = _rightBracketWidthField != null ? (float)_rightBracketWidthField.GetValue(msg) : 0f;
                                    if (offRB <= 0f) offRB = DynamicColorMod.WRightBracket;
                                    offRB += DynamicColorMod.SegmentSafetyPad;

                                    bool dirRow = DynamicColorMod.settings.showDirectionalArrow && !string.IsNullOrEmpty(cleanRecipientName);
                                    float floorW;
                                    if (dirRow)
                                    {
                                        if (DynamicColorMod.settings.showDirectionalArrowVertical)
                                        {
                                            float l1 = offLB + offSpeakerW + offBadgeW + offRB;
                                            float l2 = offArrowW + offLB + offTargetW + offRB;
                                            floorW = Mathf.Max(l1, l2);
                                        }
                                        else
                                        {
                                            floorW = offLB + offSpeakerW + offBadgeW + offArrowW + offTargetW + offRB;
                                        }
                                    }
                                    else
                                    {
                                        // Monologue row: only "[name]" is drawn.
                                        floorW = offLB + offSpeakerW + offBadgeW + offRB;
                                    }
                                    SetFloatFieldIfChanged(_nameWidthField, msg, Mathf.Max((float)_nameWidthField.GetValue(msg), floorW));
                                }
                                else if (_speakerLabelField == null && _nameWidthField != null)
                                {
                                    // LEGACY: RimTalk draws the whole PawnName in one rect.
                                    string plainDisplayName = string.IsNullOrEmpty(cleanRecipientName) ? $"[{cleanRawName}]" : $"[{cleanRawName} -> {cleanRecipientName}]";
                                    nameWidth = Text.CalcSize(plainDisplayName).x + 2f;
                                    SetFloatFieldIfChanged(_nameWidthField, msg, nameWidth);
                                }
                            }

                            // ===== [RECALCULATE LINE HEIGHT] =====
                            // NEW-STYLE RimTalk computes its own LineHeight from its own segment layout
                            // (name column alignment + FitDialogueToHeight). Overriding it here is what
                            // caused rows to overlap, so only LEGACY RimTalk gets our recalculation.
                            // NOTE: Text.Font is ALREADY GameFont.Small @ OverlayFontSize here (set above the
                            // loop), matching exactly what RimTalk's DrawMessageLog body will use to render.
                            if (_speakerLabelField == null && _lineHeightField != null)
                            {
                                float totalWidth = contentWidth;
                                float dialogueWidth = totalWidth - nameWidth - 5f;
                                if (dialogueWidth < 20f)
                                {
                                    dialogueWidth = Mathf.Max(20f, totalWidth * 0.6f);
                                }
                                float availableTextWidth = dialogueWidth - 3f;

                                // Measure on plain dialogue text (single ground truth for line counting).
                                string cleanDialogueForMeasure = string.IsNullOrEmpty(dialogue) ? "" : dialogue;

                                float textHeight = Text.CalcHeight(cleanDialogueForMeasure, availableTextWidth);

                                string plainDisplayName = string.IsNullOrEmpty(cleanRecipientName) ? $"[{cleanRawName}]" : $"[{cleanRawName} -> {cleanRecipientName}]";
                                float nameHeight = Text.CalcHeight(plainDisplayName, Mathf.Max(nameWidth, 40f));

                                float calculatedLineHeight = Mathf.Max(textHeight, nameHeight) + 2f;

                                SetFloatFieldIfChanged(_lineHeightField, msg, calculatedLineHeight);
                            }

                            // ===== [SYNC LINE HEIGHT WITH FINAL NAME WIDTH — NEW-STYLE] =====
                            // ROOT CAUSE of "最后一行显示不出来 / 不能自动换行":
                            // RimTalk measured LineHeight during cache build using ITS OWN NameWidth
                            // (without our badge width, without our forced DirectionWidth, without our
                            // vertical two-line column). Our prefix widens NameWidth AFTER that build,
                            // so at draw time the dialogue rect is NARROWER than the measured width ->
                            // the text wraps into MORE lines than LineHeight accounts for -> the extra
                            // lines overflow rowHeight and get clipped.
                            // Fix: re-measure the (colorized) dialogue with the FINAL name width, exactly
                            // like RimTalk's CalcRichTextHeight (CurFontStyle honors rich text), and keep
                            // the name-column height as a floor (two lines in vertical mode).
                            if (_speakerLabelField != null && _lineHeightField != null && _nameWidthField != null)
                            {
                                float finalNameWidth = (float)_nameWidthField.GetValue(msg);
                                // RimTalk draws rows inside inRect.ContractedBy(5f): row width = inRect.width - 10.
                                float rowWidth = Mathf.Max(60f, inRect.width - 10f);
                                float newDialogueWidth = Mathf.Max(20f, rowWidth - finalNameWidth - 5f);

                                // Measure the text that will actually be drawn (colorized; rich-text aware,
                                // same as RimTalk's CalcRichTextHeight). Tags add zero layout width.
                                string textToMeasure = string.IsNullOrEmpty(colorizedDialogue) ? (dialogue ?? "") : colorizedDialogue;

                                bool twoLineName = DynamicColorMod.settings.showDirectionalArrow
                                                   && DynamicColorMod.settings.showDirectionalArrowVertical
                                                   && (recipientPawn != null || !string.IsNullOrEmpty(cleanRecipientName));
                                float singleNameH = Mathf.Max(Text.LineHeightOf(GameFont.Small), Text.CalcSize("[" + (cleanRawName ?? "") + "]").y);
                                float nameColumnHeight = twoLineName
                                    ? Text.LineHeightOf(GameFont.Small) * 2f + 2f
                                    : singleNameH;

                                float syncedLineHeight;
                                if (DynamicColorMod.settings.isGlobalEnabled && DynamicColorMod.settings.hangIndentOverlay && !twoLineName)
                                {
                                    DynamicColorMod.SplitRichTextFirstLine(textToMeasure, newDialogueWidth, out string fl, out string rest);
                                    float restH = string.IsNullOrEmpty(rest) ? 0f : DynamicColorMod.CalcHeightShared(rest, rowWidth);
                                    syncedLineHeight = singleNameH + restH + 2f;
                                }
                                else
                                {
                                    float dialogueHeightNow = DynamicColorMod.CalcHeightShared(textToMeasure, newDialogueWidth);
                                    syncedLineHeight = Mathf.Max(dialogueHeightNow, nameColumnHeight) + 2f;
                                }

                                SetFloatFieldIfChanged(_lineHeightField, msg, syncedLineHeight);
                            }

                            // ===== v1.2.09 P2: row fully recomputed -> validate the fingerprint for
                            // next frame's short-circuit. Any later external write to the row's fields
                            // (RimTalk rebuild, another addon) changes the Dialogue field reference and
                            // invalidates us automatically.
                            rs.RawNameRef = rawName;
                            rs.DialogueFieldRef = _dialogueField?.GetValue(msg) as string;
                            rs.SpeakerProbe = speakerProbe;
                            rs.SettingsFlags = CurrentLayoutFlags();
                            rs.FontSize = GetOverlayFontSize();
                            rs.RowWidth = inRect.width;
                            rs.TimeBucket = p2Bucket;
                            rs.LastEffect = DynamicColorMod.settings.enableChatColoring
                                ? DynamicColorMod.GetSpeechEffectKind(speaker)   // resolved speaker, not the probe (probe may be null)
                                : 0;
                            rs.LastEffBucket = p2EffBucket;
                            rs.Valid = true;
                        }

                        // ===== [OVERLAY HANGING INDENT RENDERER] =====
                        // When hangIndentOverlay is ON, draw the overlay rows directly so line 1 starts
                        // after the name and wrapped lines (line 2+) wrap back to the left edge across
                        // the full width of the overlay, instead of being cramped in a narrow right column.
                        if (DynamicColorMod.settings.isGlobalEnabled
                            && DynamicColorMod.settings.hangIndentOverlay
                            && _speakerLabelField != null
                            && _lineHeightField != null
                            && _nameWidthField != null)
                        {
                            try
                            {
                                Rect contentRect = inRect.ContractedBy(5f);
                                float currentY = contentRect.yMax;

                                if (_drawParticipantsMethod == null)
                                    _drawParticipantsMethod = AccessTools.Method(__instance.GetType(), "DrawParticipants");

                                bool showGroupColors = GetOverlayShowGroupColors();

                                for (int i = 0; i < list.Count; i++)
                                {
                                    var message = list[i];
                                    if (message == null) continue;
                                    Type t = message.GetType();
                                    if (_conversationIdField == null) _conversationIdField = AccessTools.Field(t, "ConversationId") ?? AccessTools.Field(t, "conversationId");
                                    if (_isUserEnteredField == null) _isUserEnteredField = AccessTools.Field(t, "IsUserEntered") ?? AccessTools.Field(t, "isUserEntered");
                                    if (_talkTypeField == null) _talkTypeField = AccessTools.Field(t, "TalkType") ?? AccessTools.Field(t, "talkType");

                                    float lh = (float)_lineHeightField.GetValue(message);
                                    float remainingHeight = currentY - contentRect.y;
                                    if (i > 0 && lh > remainingHeight) break;

                                    float rowHeight = i == 0 ? Mathf.Min(lh, remainingHeight) : lh;
                                    currentY -= rowHeight;

                                    if (showGroupColors && _conversationIdField != null)
                                    {
                                        try
                                        {
                                            int convId = (int)_conversationIdField.GetValue(message);
                                            Color groupColor = UIUtil.GetConversationColor(convId);
                                            if (groupColor != Color.clear)
                                                Widgets.DrawBoxSolid(new Rect(inRect.x, currentY, 2.5f, rowHeight), groupColor);
                                        }
                                        catch { }
                                    }

                                    Rect rowRect = new Rect(contentRect.x, currentY, contentRect.width, rowHeight);
                                    float msgNameWidth = (float)_nameWidthField.GetValue(message);
                                    string msgDiag = _dialogueField != null ? (_dialogueField.GetValue(message) as string ?? "") : "";
                                    // v1.4.4+: cache TargetLabel is always null — read the direction map instead.
                                    Patch_DrawMessageLog_Manual.OverlayDirectionInfo msgDir =
                                        FrameDirections.TryGetValue(message, out var md) ? md : null;
                                    string msgTargetLabel = msgDir != null ? msgDir.TargetName : null;

                                    bool isUserEntered = false;
                                    if (_isUserEnteredField != null)
                                    {
                                        try { isUserEntered = (bool)_isUserEnteredField.GetValue(message); } catch { }
                                    }
                                    string talkTypeStr = "";
                                    if (_talkTypeField != null)
                                    {
                                        try { talkTypeStr = _talkTypeField.GetValue(message)?.ToString() ?? ""; } catch { }
                                    }

                                    bool isAnnouncement = isUserEntered && talkTypeStr == "Announcement";
                                    bool isUser = isUserEntered && talkTypeStr == "User";

                                    bool twoLine = DynamicColorMod.settings.showDirectionalArrow
                                                   && DynamicColorMod.settings.showDirectionalArrowVertical
                                                   && !string.IsNullOrEmpty(msgTargetLabel);

                                    float firstH = Mathf.Max(Text.LineHeightOf(GameFont.Small), Text.CalcSize("[A]").y);
                                    Rect participantRowRect = twoLine
                                        ? rowRect
                                        : new Rect(rowRect.x, rowRect.y, rowRect.width, Mathf.Min(firstH, rowRect.height));

                                    Color origColor = GUI.color;
                                    if (isAnnouncement)
                                    {
                                        Widgets.DrawBoxSolid(rowRect, AnnounceBgColor);
                                        GUI.color = AnnounceNameColor;
                                    }
                                    else if (isUser)
                                    {
                                        GUI.color = UserNameColor;
                                    }

                                    // Route participant drawing through OUR Prefix when a direction exists
                                    // (direct Invoke would bypass Harmony and lose the arrow on v1.4.4).
                                    // Our Prefix returns false-y via exception-safe fallback; simplest correct
                                    // approach: call our Prefix first — if it handled the row (returned false),
                                    // skip the native invoke entirely.
                                    bool handledByUs = false;
                                    try
                                    {
                                        handledByUs = !Patch_RimTalkDrawParticipants.Prefix(participantRowRect, message);
                                    }
                                    catch { }
                                    if (!handledByUs)
                                        _drawParticipantsMethod?.Invoke(null, new object[] { participantRowRect, message });

                                    if (isAnnouncement) GUI.color = AnnounceTextColor;
                                    else if (isUser) GUI.color = UserTextColor;
                                    else GUI.color = Color.white;

                                    if (!twoLine)
                                    {
                                        float firstLineW = Mathf.Max(20f, rowRect.width - msgNameWidth - 5f);
                                        float fullW = rowRect.width;
                                        DynamicColorMod.SplitRichTextFirstLine(msgDiag, firstLineW, out string fl, out string rest);

                                        Rect firstRect = new Rect(rowRect.x + msgNameWidth + 5f, rowRect.y, firstLineW, Mathf.Min(firstH, rowRect.height));
                                        Widgets.Label(firstRect, fl);

                                        if (!string.IsNullOrEmpty(rest) && rowRect.height > firstH)
                                        {
                                            float restH = rowRect.height - firstH;
                                            Rect restRect = new Rect(rowRect.x, rowRect.y + firstH, fullW, restH);
                                            Widgets.Label(restRect, rest);
                                        }
                                    }
                                    else
                                    {
                                        float dialogueWidth = Mathf.Max(1f, rowRect.width - msgNameWidth - 5f);
                                        Rect dialogueRect = new Rect(rowRect.x + msgNameWidth + 5f, rowRect.y, dialogueWidth, rowRect.height);
                                        Widgets.Label(dialogueRect, msgDiag);
                                    }

                                    GUI.color = origColor;
                                }

                                Text.Font = prevFont;
                                Text.fontStyles[(int)GameFont.Small].fontSize = prevSmallFontSize;
                                Text.Anchor = prevAnchor;
                                return false;
                            }
                            catch (Exception drawEx)
                            {
                                Log.Error($"[RimTalk DynamicColors] Error in Overlay Hanging Indent draw: {drawEx}");
                            }
                        }

                        // Restore the original font now that all measurements are done. RimTalk's
                        // DrawMessageLog body (which runs AFTER this Prefix) sets its own font at
                        // the start and restores it at the end, so we must NOT leave our override
                        // in place when the body begins.
                        Text.Font = prevFont;
                        Text.fontStyles[(int)GameFont.Small].fontSize = prevSmallFontSize;
                        Text.Anchor = prevAnchor;
                    }
                }
                catch (Exception ex)
                {
                    Log.Error($"[RimTalk DynamicColors] Error in DrawMessageLog Prefix: {ex}");
                }
            }
            return true;
        }

        public static void Postfix(object __instance)
        {
            DynamicColorMod.IsDrawingChatLog = false;
        }
    }


    // ===== DIRECTIONAL PARTICIPANT NAMES (self-drawn; replaces RimTalk's native segments) =====
    // When the mod is enabled and a two-participant [A -> B] line is shown, this Prefix fully owns the
    // participant column so that BRACKETS follow each pawn's own identity color (e.g. a visitor speaker
    // gets cyan brackets) instead of RimTalk's default white, while the arrow "->" stays default white.
    //
    // VERTICAL mode (main arrow ON + vertical stack ON): draws two lines inside the name column:
    //   line1: [A]       <- brackets use speaker A's identity color
    //   line2: -> [B]    <- arrow white, [B] brackets use recipient B's identity color
    //                         (B has no Pawn -> falls back to A's identity color)
    //
    // HORIZONTAL mode: replicates RimTalk's native segmented layout but re-colors:
    //   [A -> B]  <- outer brackets use speaker A's identity color, arrow stays white
    // Names keep our colored SpeakerLabel/TargetLabel and remain clickable (jump to pawn).
    public static class Patch_RimTalkDrawParticipants
    {
        private static FieldInfo _speakerLabelField;
        private static FieldInfo _targetLabelField;
        private static FieldInfo _targetPawnInstField;
        private static FieldInfo _pawnInstField;
        private static FieldInfo _nameWidthField;
        private static FieldInfo _leftBracketWidthField;
        private static FieldInfo _speakerWidthField;
        private static FieldInfo _directionWidthField;
        private static FieldInfo _targetWidthField;
        private static FieldInfo _rightBracketWidthField;
        private static FieldInfo _isUserEnteredField;
        private static MethodInfo _drawClickableNameMethod;
        private static readonly Regex RichTagStripRegex = new Regex("<.*?>", RegexOptions.Compiled);

        // v1.2.09 P2: single-slot memo for the horizontal target label (built per row per frame).
        private static string _memoTargetRef, _memoTargetHex;
        private static bool _memoTargetBold;
        private static string _memoTargetLabel;
        private static string MemoTargetLabel(string targetLabel, Color color, bool bold)
        {
            string hex = DynamicColorMod.ToHtmlRgbCached(color);
            if (ReferenceEquals(_memoTargetRef, targetLabel) && _memoTargetHex == hex && _memoTargetBold == bold)
                return _memoTargetLabel;
            _memoTargetRef = targetLabel; _memoTargetHex = hex; _memoTargetBold = bold;
            _memoTargetLabel = $"<color=#{hex}>{targetLabel}</color>";
            if (bold) _memoTargetLabel = $"<b>{_memoTargetLabel}</b>";
            return _memoTargetLabel;
        }

        // v1.2.09 P2: single-slot memo for the vertical two-line layout "[A]" / "-> [B]".
        private static string _memoVSpeakerRef, _memoVSpeakerHex, _memoVTargetRef, _memoVTargetHex, _memoVTargetHexCustom, _memoVLine1, _memoVLine2;
        private static bool _memoVBold;
        private static string MemoVerticalLines(string speakerLabel, string speakerHex, string targetLabel, string targetHex, string targetHexCustom, bool bold, out string line2)
        {
            if (ReferenceEquals(_memoVSpeakerRef, speakerLabel) && _memoVSpeakerHex == speakerHex
                && ReferenceEquals(_memoVTargetRef, targetLabel) && _memoVTargetHex == targetHex
                && _memoVTargetHexCustom == targetHexCustom && _memoVBold == bold)
            {
                line2 = _memoVLine2;
                return _memoVLine1;
            }
            _memoVSpeakerRef = speakerLabel; _memoVSpeakerHex = speakerHex;
            _memoVTargetRef = targetLabel; _memoVTargetHex = targetHex; _memoVTargetHexCustom = targetHexCustom; _memoVBold = bold;
            _memoVLine1 = $"<color=#{speakerHex}>[</color>{speakerLabel}<color=#{speakerHex}>]</color>";
            string vTargetName = $"<color=#{targetHexCustom}>{targetLabel}</color>";
            if (bold) vTargetName = $"<b>{vTargetName}</b>";
            _memoVLine2 = $"<color=#FFFFFF>-></color> <color=#{targetHex}>[</color>{vTargetName}<color=#{targetHex}>]</color>";
            line2 = _memoVLine2;
            return _memoVLine1;
        }

        private static void DrawName(Rect rect, string label, Pawn pawn)
        {
            if (_drawClickableNameMethod != null)
            {
                try { _drawClickableNameMethod.Invoke(null, new object[] { rect, label, pawn, false }); return; }
                catch { }
            }
            Widgets.Label(rect, label);
        }

        public static bool Prefix(Rect rowRect, object message)
        {
            if (DynamicColorMod.settings == null ||
                !DynamicColorMod.settings.isGlobalEnabled ||
                message == null)
            {
                return true; // mod disabled -> RimTalk draws natively
            }

            try
            {
                System.Type t = message.GetType();
                if (_speakerLabelField == null) _speakerLabelField = AccessTools.Field(t, "SpeakerLabel") ?? AccessTools.Field(t, "speakerLabel");
                if (_targetLabelField == null) _targetLabelField = AccessTools.Field(t, "TargetLabel") ?? AccessTools.Field(t, "targetLabel");
                if (_targetPawnInstField == null) _targetPawnInstField = AccessTools.Field(t, "TargetPawnInstance") ?? AccessTools.Field(t, "targetPawnInstance");
                if (_pawnInstField == null) _pawnInstField = AccessTools.Field(t, "PawnInstance") ?? AccessTools.Field(t, "pawnInstance");
                if (_nameWidthField == null) _nameWidthField = AccessTools.Field(t, "NameWidth") ?? AccessTools.Field(t, "nameWidth");
                if (_leftBracketWidthField == null) _leftBracketWidthField = AccessTools.Field(t, "LeftBracketWidth") ?? AccessTools.Field(t, "leftBracketWidth");
                if (_speakerWidthField == null) _speakerWidthField = AccessTools.Field(t, "SpeakerWidth") ?? AccessTools.Field(t, "speakerWidth");
                if (_directionWidthField == null) _directionWidthField = AccessTools.Field(t, "DirectionWidth") ?? AccessTools.Field(t, "directionWidth");
                if (_targetWidthField == null) _targetWidthField = AccessTools.Field(t, "TargetWidth") ?? AccessTools.Field(t, "targetWidth");
                if (_rightBracketWidthField == null) _rightBracketWidthField = AccessTools.Field(t, "RightBracketWidth") ?? AccessTools.Field(t, "rightBracketWidth");
                if (_isUserEnteredField == null) _isUserEnteredField = AccessTools.Field(t, "IsUserEntered") ?? AccessTools.Field(t, "isUserEntered");
                if (_speakerLabelField == null || _targetLabelField == null) return true;

                // User-typed messages (announcements / direct user text) keep RimTalk's native styling
                // (its DrawMessageLog sets AnnounceNameColor/UserNameColor before calling DrawParticipants).
                if (_isUserEnteredField != null)
                {
                    try { if ((bool)_isUserEnteredField.GetValue(message)) return true; } catch { }
                }

                if (_drawClickableNameMethod == null)
                {
                    Type utilType = AccessTools.TypeByName("RimTalk.UI.UIUtil");
                    _drawClickableNameMethod = utilType == null ? null
                        : AccessTools.Method(utilType, "DrawClickablePawnName",
                            new Type[] { typeof(Rect), typeof(string), typeof(Pawn), typeof(bool) });
                }

                // ===== [RimTalk v1.4.4+] SOURCE OF TRUTH: the FrameDirections map =====
                // RimTalk's cache no longer carries TargetLabel (null) / DirectionWidth (0), so the old
                // "read TargetLabel from the cache" path is dead. Patch_DrawMessageLog_Manual publishes
                // the true recipient (resolved from our first-hand SessionHistory) every frame BEFORE
                // rows are drawn.
                Patch_DrawMessageLog_Manual.OverlayDirectionInfo dir =
                    Patch_DrawMessageLog_Manual.FrameDirections.TryGetValue(message, out var d) ? d : null;

                // v1.2.05 REGRESSION FIX (player report): the arrow toggle must be honored HERE too.
                // In v1.2.04 the publisher wrote FrameDirections unconditionally and this consumer drew
                // "[A -> B]" even with the arrow OFF, while the name-coloring branch sized NameWidth for
                // a bare "[A]" — dialogue text then overlapped the arrow/target. Forcing dir = null when
                // the toggle is OFF routes to the monologue renderer (colored [A], wrap fix, no arrow),
                // which matches the NameWidth the coloring branch reserved.
                if (dir != null && !DynamicColorMod.settings.showDirectionalArrow)
                    dir = null;

                // ROOT CAUSE of "[慕尼" + wrapped "]": RimTalk (and our old code) measures each segment
                // with CalcSize and draws into an EXACT-FIT rect while GUI.Label has word wrap ON — CJK
                // chars may break between any two characters, and sub-pixel rounding makes the last char
                // "not quite fit" and fold onto a hidden second line. Fix: draw everything with
                // Text.WordWrap = false and add a small safety pad to each segment rect.
                bool wrapPrev = Text.WordWrap;
                Text.WordWrap = false;

                if (dir == null || string.IsNullOrEmpty(dir.TargetName))
                {
                    // MONOLOGUE: take over from RimTalk's exact-fit renderer so "[A]" never wraps.
                    string monoLabel = _speakerLabelField.GetValue(message) as string;
                    if (string.IsNullOrEmpty(monoLabel)) { Text.WordWrap = wrapPrev; return true; }

                    Pawn monoPawn = _pawnInstField?.GetValue(message) as Pawn;
                    Color monoColor = monoPawn != null ? PawnNameColorUtility.PawnNameColorOf(monoPawn) : Color.white;

                    string monoPlain = DynamicColorMod.StripTagsTrimmedCached(monoLabel);
                    float mLB = DynamicColorMod.WLeftBracket;
                    float mRB = DynamicColorMod.WRightBracket;
                    float mW = Text.CalcSize(monoPlain).x + 1f;

                    GameFont mPrevFont = Text.Font;
                    TextAnchor mPrevAnchor = Text.Anchor;
                    Color mPrevGui = GUI.color;
                    Text.Anchor = TextAnchor.UpperLeft;

                    GUI.color = monoColor;
                    Widgets.Label(new Rect(rowRect.x, rowRect.y, mLB + 2f, rowRect.height), "[");
                    GUI.color = Color.white;
                    DrawName(new Rect(rowRect.x + mLB + 1f, rowRect.y, mW, rowRect.height), monoLabel, monoPawn);
                    GUI.color = monoColor;
                    Widgets.Label(new Rect(rowRect.x + mLB + 1f + mW, rowRect.y, mRB + 2f, rowRect.height), "]");

                    GUI.color = mPrevGui;
                    Text.Anchor = mPrevAnchor;
                    Text.Font = mPrevFont;
                    Text.WordWrap = wrapPrev;
                    return false;
                }

                string speakerLabel = _speakerLabelField.GetValue(message) as string;
                string targetLabel = dir.TargetName;

                Pawn speakerPawn = _pawnInstField?.GetValue(message) as Pawn;
                Pawn targetPawn = dir.TargetPawn;

                Color speakerColor = Color.white;
                if (speakerPawn != null) speakerColor = PawnNameColorUtility.PawnNameColorOf(speakerPawn);
                string speakerHex = DynamicColorMod.ToHtmlRgbCached(speakerColor);

                bool vertical = DynamicColorMod.settings.showDirectionalArrow && DynamicColorMod.settings.showDirectionalArrowVertical;

                // ===== UNCONDITIONAL plain-text re-measure (v1.2.04, bold-aware since v1.2.07) =====
                // Widths in RimTalk's cache are stale/zero on v1.4.4 (target fields dropped) and were
                // measured against a DIFFERENT font at cache-build time. Re-measure everything here,
                // right before drawing, with tag-free text under the CURRENT font.
                // v1.2.07: measure with the SAME WEIGHT the glyph is rendered with (<b> tags are
                // stripped by Text.CalcSize, so bold names used to be under-measured by exactly the
                // amount that let the dialogue text press onto the bold target name).
                // NOTE: speakerLabel as written by the DrawMessageLog prefix is "{badge}{name}" wrapped
                // in one <color> tag, so its stripped text ALREADY contains the badge characters — never
                // add badgeW again on top (double-count inflated NameWidth and squeezed the dialogue).
                string plainSpeakerFull = DynamicColorMod.StripTagsTrimmedCached(speakerLabel ?? "");
                if (string.IsNullOrEmpty(plainSpeakerFull)) plainSpeakerFull = speakerPawn?.LabelShort ?? "";
                bool speakerBoldRender = !string.IsNullOrEmpty(speakerLabel)
                                         && speakerLabel.IndexOf("<b>", StringComparison.OrdinalIgnoreCase) >= 0;
                string badgeText = dir.Badge ?? "";
                float badgeW = string.IsNullOrEmpty(badgeText) ? 0f : DynamicColorMod.MeasureTextWidth(badgeText, false);
                float speakerW;
                if (!string.IsNullOrEmpty(badgeText) && plainSpeakerFull.EndsWith(badgeText.Trim()))
                    speakerW = DynamicColorMod.MeasureTextWidth(plainSpeakerFull, speakerBoldRender);   // badge already inside
                else
                    speakerW = DynamicColorMod.MeasureTextWidth(plainSpeakerFull, speakerBoldRender) + badgeW; // defensive: badge separate
                // Shared safety pad: CalcSize vs rendered glyphs can differ by sub-pixel rounding.
                speakerW += DynamicColorMod.SegmentSafetyPad;
                float leftBW = DynamicColorMod.WLeftBracket;
                float rightBW = DynamicColorMod.WRightBracket;
                bool targetBoldMeasured;
                DynamicColorMod.GetPawnCustomColor(targetPawn, targetLabel, out targetBoldMeasured);
                float targetW = DynamicColorMod.MeasureTextWidth(targetLabel, targetBoldMeasured) + DynamicColorMod.SegmentSafetyPad;
                float dirW = DynamicColorMod.WArrowSpaced + DynamicColorMod.SegmentSafetyPad;
                float arrowW2 = DynamicColorMod.WArrowPlain;
                if (vertical)
                {
                    // line1: "[A]" -> speaker identity brackets; line2: "A -> [B]" -> arrow white,
                    // B brackets = B identity when B has a Pawn, else default white (e.g. tamed animals).
                    // v1.2.09 P2: both lines memoized (single slot — one vertical row drawn per call).
                    Color targetColor = targetPawn != null ? PawnNameColorUtility.PawnNameColorOf(targetPawn) : Color.white;
                    string targetHex = DynamicColorMod.ToHtmlRgbCached(targetColor);
                    bool vBoldOut;
                    Color vTargetCustom = DynamicColorMod.GetPawnCustomColor(targetPawn, targetLabel, out vBoldOut);
                    string vTargetHexCustom = DynamicColorMod.ToHtmlRgbCached(vTargetCustom);
                    string line1 = MemoVerticalLines(speakerLabel, speakerHex, targetLabel, targetHex, vTargetHexCustom, vBoldOut, out string line2);

                    float line1W = leftBW + speakerW + rightBW;
                    float line2W = arrowW2 + leftBW + targetW + rightBW;
                    float nameWidth = Mathf.Max(line1W, line2W, 20f) + 4f;
                    if (nameWidth > rowRect.width) nameWidth = rowRect.width;

                    float lineHeight = rowRect.height * 0.5f;
                    if (lineHeight < 1f) lineHeight = 1f;

                    GameFont prevFont = Text.Font;
                    TextAnchor prevAnchor = Text.Anchor;
                    Text.Anchor = TextAnchor.UpperLeft;

                    Widgets.Label(new Rect(rowRect.x, rowRect.y, nameWidth, lineHeight + 1f), line1);
                    Widgets.Label(new Rect(rowRect.x, rowRect.y + lineHeight, nameWidth, lineHeight + 1f), line2);

                    Text.Anchor = prevAnchor;
                    Text.Font = prevFont;
                    Text.WordWrap = wrapPrev;

                    return false; // skip RimTalk's own horizontal participant drawing
                }

                // ===== HORIZONTAL [A -> B] =====
                // Outer brackets = speaker identity color; arrow stays white; names keep our colored labels
                // and remain clickable (jump to pawn) via UIUtil.DrawClickablePawnName (reflection, safe fallback).
                // Target name color: our custom color scheme (GetPawnCustomColor), matching the history
                // window — this is what fixes "target name always white".

                GameFont hPrevFont = Text.Font;
                TextAnchor hPrevAnchor = Text.Anchor;
                Text.Anchor = TextAnchor.UpperLeft;

                // v1.2.09 P2: target colored label memo (per target label instance + bold flag +
                // target color). The horizontal path builds this string every frame per row.
                bool targetBoldOut;
                Color targetCustomColor = DynamicColorMod.GetPawnCustomColor(targetPawn, targetLabel, out targetBoldOut);
                string targetColoredLabel = MemoTargetLabel(targetLabel, targetCustomColor, targetBoldOut);
                float x = rowRect.x;
                Color prevGuiColor = GUI.color;

                GUI.color = speakerColor;
                Widgets.Label(new Rect(x, rowRect.y, leftBW + 2f, rowRect.height), "[");
                x += leftBW + 1f;

                GUI.color = Color.white;
                DrawName(new Rect(x, rowRect.y, speakerW + 2f, rowRect.height), speakerLabel, speakerPawn);
                x += speakerW;

                GUI.color = Color.white;
                Widgets.Label(new Rect(x, rowRect.y, dirW + 2f, rowRect.height), " -> ");
                x += dirW;

                GUI.color = Color.white;
                DrawName(new Rect(x, rowRect.y, targetW + 2f, rowRect.height), targetColoredLabel, targetPawn);
                x += targetW;

                GUI.color = speakerColor;
                Widgets.Label(new Rect(x, rowRect.y, rightBW + 2f, rowRect.height), "]");

                GUI.color = prevGuiColor;
                Text.Anchor = hPrevAnchor;
                Text.Font = hPrevFont;
                Text.WordWrap = wrapPrev;

                return false; // skip RimTalk's native horizontal drawing (we re-colored it)
            }
            catch
            {
                return true;
            }
        }
    }

    // ===== RIMTALK NATIVE SPEECH BUBBLES (v1.2.6+) =====
    // RimTalk now ships its own SpeechBubbleDrawer (drawn via a MapInterfaceOnGUI_BeforeMainTabs postfix).
    // Its bubbles are plain text (bubble.WrappedText / bubble.Text are public fields). This Prefix runs
    // before SpeechBubbleDrawer.DrawBubbles() and colorizes every active bubble's WrappedText so our
    // "原生气泡支持" toggle covers RimTalk's native bubbles exactly like the old Interaction Bubbles path.
    // Performance: only a handful of bubbles are ever active (1-3 per pawn), ColorizeString has internal
    // caches, and already-colored WrappedText is skipped via the same guard used by the overlay.
    public static class Patch_RimTalkSpeechBubbleDrawer
    {
        private static FieldInfo _activeBubblesField;
        private static FieldInfo _wrappedTextField;
        private static FieldInfo _pawnField;
        private static FieldInfo _isAnnouncementField;

        // v1.2.11: full per-bubble colorization state (weak, keyed by the bubble object).
        //   RawRef     = the plain text RimTalk put into WrappedText (pre-our-colors)
        //   ColoredRef = the string we last wrote back (ref-matched each frame)
        //   EffectKind = effect baked into ColoredRef (0 none / 1 rainbow / 2 B&W wave) or
        //                -1 = foreign rich text (RimTalk/other mod styling) — never touch again
        // Rainbow and (since v1.2.11) B&W are animated, so colored bubbles are RE-RENDERED from
        // RawRef each frame; the inner 50ms/200ms throttles make that free between ticks, and the
        // reference compare skips redundant field writes. When the effect ends (hediff expiry or
        // 清凉茶) the raw text is written back — the bubble un-colors for real.
        private class BubbleColorState
        {
            public string RawRef;
            public string ColoredRef;
            public int EffectKind;
            public float LastRender;
        }
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, BubbleColorState> _bubbleStates =
            new System.Runtime.CompilerServices.ConditionalWeakTable<object, BubbleColorState>();

        public static void Prefix()
        {
            if (DynamicColorMod.settings == null ||
                !DynamicColorMod.settings.isGlobalEnabled ||
                !DynamicColorMod.settings.enableNativeBubbleSupport ||
                !DynamicColorMod.settings.enableBubblesSync)
            {
                return;
            }

            try
            {
                if (_activeBubblesField == null)
                    _activeBubblesField = AccessTools.Field(typeof(SpeechBubbleDrawer), "ActiveBubbles");
                if (_activeBubblesField == null) return;

                var activeBubbles = _activeBubblesField.GetValue(null) as System.Collections.IList;
                if (activeBubbles == null || activeBubbles.Count == 0) return;

                for (int i = 0; i < activeBubbles.Count; i++)
                {
                    object bubble = activeBubbles[i];
                    if (bubble == null) continue;

                    if (_wrappedTextField == null)
                        _wrappedTextField = AccessTools.Field(bubble.GetType(), "WrappedText");
                    if (_pawnField == null)
                        _pawnField = AccessTools.Field(bubble.GetType(), "Pawn");
                    if (_wrappedTextField == null) return;

                    string wrapped = _wrappedTextField.GetValue(bubble) as string;
                    if (string.IsNullOrEmpty(wrapped)) continue;

                    Pawn pawn = _pawnField?.GetValue(bubble) as Pawn;

                    // Announcements keep their own tinted styling (name/type coloring not applied).
                    bool isAnnouncement = false;
                    if (_isAnnouncementField == null)
                        _isAnnouncementField = AccessTools.Field(bubble.GetType(), "IsAnnouncement");
                    if (_isAnnouncementField != null)
                    {
                        try { isAnnouncement = (bool)_isAnnouncementField.GetValue(bubble); } catch { }
                    }
                    if (isAnnouncement) continue;

                    // v1.2.11: state-driven processing (animation + un-color on effect end).
                    int eff = DynamicColorMod.settings.enableChatColoring
                        ? DynamicColorMod.GetSpeechEffectKind(pawn)
                        : 0;
                    BubbleColorState state;
                    if (!_bubbleStates.TryGetValue(bubble, out state))
                    {
                        state = new BubbleColorState();
                        _bubbleStates.Add(bubble, state);
                    }
                    float now = Time.realtimeSinceStartup;

                    Func<int, string, string> render = (kind, raw) =>
                    {
                        if (kind == 1) return DynamicColorMod.GenerateRainbowText(raw);
                        if (kind == 2) return DynamicColorMod.GenerateBlackWhiteText(raw);
                        // eff == 0: full pipeline (keyword/self-talk coloring), effect branch no-ops.
                        Pawn prev = DynamicColorMod.CurrentProcessingPawn;
                        DynamicColorMod.CurrentProcessingPawn = pawn;
                        try { return DynamicColorMod.ColorizeString(raw); }
                        finally { DynamicColorMod.CurrentProcessingPawn = prev; }
                    };

                    if (state.EffectKind == -1)
                    {
                        continue; // foreign rich text (RimTalk styling / other mod): never touch
                    }

                    if (state.ColoredRef != null && ReferenceEquals(wrapped, state.ColoredRef))
                    {
                        // This is OUR string from a previous frame.
                        if (eff == 0)
                        {
                            if (state.EffectKind != 0)
                            {
                                // Effect ended (hediff expired or 清凉茶): re-render from the raw text
                                // (regular coloring only) — effectively un-colors the bubble.
                                string styled = render(0, state.RawRef);
                                if (!ReferenceEquals(styled, wrapped)) _wrappedTextField.SetValue(bubble, styled);
                                state.ColoredRef = styled;
                                state.EffectKind = 0;
                                state.LastRender = now;
                            }
                            continue;
                        }
                        if (eff == state.EffectKind && now - state.LastRender < (eff == 1 ? 0.05f : 0.2f))
                            continue; // between animation ticks
                        string rerendered = render(eff, state.RawRef);
                        if (!ReferenceEquals(rerendered, wrapped)) _wrappedTextField.SetValue(bubble, rerendered);
                        state.ColoredRef = rerendered;
                        state.EffectKind = eff;
                        state.LastRender = now;
                        continue;
                    }

                    if (state.RawRef != null && ReferenceEquals(wrapped, state.RawRef))
                    {
                        // Raw text known but not (yet) colored by us: apply the current styling —
                        // keyword coloring when eff==0, effect rendering otherwise.
                        // v1.2.12 FIX: the old "if (eff == 0) continue;" recorded the raw text but
                        // NEVER ran the keyword pipeline, so bubbles of pawns WITHOUT an effect
                        // stayed permanently all-white while their overlay rows colored fine.
                        string coloredNow = render(eff, wrapped);
                        if (!ReferenceEquals(coloredNow, wrapped)) _wrappedTextField.SetValue(bubble, coloredNow);
                        state.ColoredRef = coloredNow;
                        state.EffectKind = eff;
                        state.LastRender = now;
                        continue;
                    }

                    if (wrapped.Contains("<color=") || wrapped.Contains("<b>"))
                    {
                        // External rich text (RimTalk native styling or another mod) — lock this bubble.
                        state.RawRef = wrapped;
                        state.ColoredRef = wrapped;
                        state.EffectKind = -1;
                        continue;
                    }

                    // Plain, unseen text → remember raw base and apply current styling immediately
                    // (keyword coloring for eff==0, effect strings otherwise — no one-frame white gap).
                    state.RawRef = wrapped;
                    string styledFresh = render(eff, wrapped);
                    if (!ReferenceEquals(styledFresh, wrapped)) _wrappedTextField.SetValue(bubble, styledFresh);
                    state.ColoredRef = styledFresh;
                    state.EffectKind = eff;
                    state.LastRender = now;
                }
            }
            catch { }
        }
    }

    // ===== v1.2.08: PERF MONITOR TICK (default OFF, opt-in from settings) =====
    // UIRootOnGUI runs once per GUI frame — the cheapest place to sample GC allocation stats.
    [HarmonyPatch(typeof(UIRoot), "UIRootOnGUI")]
    public static class Patch_UIRoot_PerfTick
    {
        public static void Postfix()
        {
            DynamicColorMod.PerfMonitor_Tick();
            PersonaStyleSync.Tick();
        }
    }

    // ===== v1.2.13: TRAIT SPEAKING-STYLE -> RIMTALK PERSONA BOX (杀马特 / 葬爱家族) =====
    // The style directive is written into RimTalk's own per-pawn persona storage —
    // Hediff_Persona.Personality (hediff def "RimTalk_PersonaData"), the exact text the
    // persona UI's 性格 box shows and edits, persisted with the save and carried verbatim
    // into the prompt's [P1] persona section. Every 5s: pawn has the trait and no
    // 清语静心 -> ensure our block is present; trait gone or suppressed (环缘水) -> strip
    // it. Player-edited persona text is preserved; only lines containing our marker are
    // managed. The persona hediff is never created by us — RimTalk creates it on read.
    public static class PersonaStyleSync
    {
        private static float _nextScan;

        private const string ShamateStyle =
            "说话风格（必须遵守）：这个人的说话方式完全模仿2008年中国互联网的『杀马特』非主流文化。" +
            "使用火星文：把『我』写作『莪』、『你』写作『伱』、『的』写作『啲』，简繁混排，偶尔插入装饰符号如 灬、℡、╰☆╮、↘、ヾ。" +
            "内容围绕TA引以为傲的杀马特发型、疼痛青春、被家人误解的心酸与倔强、对非主流审美的死忠。" +
            "语气做作浮夸但内心真诚，句尾常拖『~』或『...』。每句话都必须体现火星文风格。";

        private const string ZangaiStyle =
            "说话风格（必须遵守）：这个人的说话方式完全模仿『葬爱家族』的QQ空间非主流文风。" +
            "多愁善感，为赋新词强说愁。常用繁体字，自称可用『殇』、『莪』，意象离不开烟雨、残月、泪、彼岸花、天涯。" +
            "多用短句、省略号，像伤感QQ签名一样对一切下结论（例：『幸福，硪不配拥有。』）。" +
            "情绪永远是淡淡的忧伤与失望，但仍在默默等待一个不辜负TA的人。每句话都必须体现这种风格。";

        private const string PersonaHediffDefName = "RimTalk_PersonaData";
        private const string StyleMarker = "【RTDC说话风格】";
        private static HediffDef _personaDef;
        private static readonly HashSet<string> _syncLogged = new HashSet<string>();

        // Called every frame from the perf-tick postfix; internally throttled to a 5s scan.
        public static void Tick()
        {
            var s = DynamicColorMod.settings;
            if (s == null || !s.isGlobalEnabled) return;
            if (Current.ProgramState != ProgramState.Playing || Current.Game == null) return;
            if (Time.unscaledTime < _nextScan) return;
            _nextScan = Time.unscaledTime + 5f;
            try
            {
                var pawns = PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive;
                if (pawns == null) return;
                for (int i = 0; i < pawns.Count; i++)
                {
                    var p = pawns[i];
                    if (p == null || p.IsPlayer() || !p.RaceProps.Humanlike) continue;
                    ApplyToPawn(p);
                }
            }
            catch { }
        }

        private static void ApplyToPawn(Pawn pawn)
        {
            bool shamate = DynamicColorMod.HasShamateTrait(pawn);
            bool zangai = !shamate && DynamicColorMod.HasZangaiTrait(pawn);
            // 清语静心 (环缘水) suppresses the style for 3 days; trait kept, style resumes after.
            bool wantStyle = (shamate || zangai) && !DynamicColorMod.TraitEffectsSuppressed(pawn);

            if (_personaDef == null) _personaDef = DefDatabase<HediffDef>.GetNamedSilentFail(PersonaHediffDefName);
            if (_personaDef == null) return;

            // Non-adding lookup: never create the persona hediff ourselves.
            var persona = pawn.health?.hediffSet?.GetFirstHediffOfDef(_personaDef, false) as RimTalk.Data.Hediff_Persona;
            if (persona == null) return;
            string current = persona.Personality ?? "";

            if (!wantStyle)
            {
                if (current.Contains(StyleMarker))
                {
                    persona.Personality = RemoveBlock(current);
                    DynamicColorMod.DiagOnce("personaOff:" + pawn.ThingID, "已从人格设定移除说话风格: " + pawn.LabelShortCap);
                }
                return;
            }

            string block = StyleMarker + (shamate ? ShamateStyle : ZangaiStyle);
            string baseText = RemoveBlock(current).TrimEnd();
            string desired = string.IsNullOrEmpty(baseText) ? block : baseText + "\n" + block;
            if (persona.Personality != desired)
            {
                persona.Personality = desired;
                if (_syncLogged.Add(pawn.ThingID))
                    Log.Message("[RTDC 状态] 已将说话风格写入人格设定: " + pawn.LabelShortCap + " -> " + (shamate ? "杀马特火星文" : "葬爱家族"));
            }
        }

        // Strip every line containing our marker; leaves all other (player/RimTalk) text intact.
        private static string RemoveBlock(string text)
        {
            if (string.IsNullOrEmpty(text) || !text.Contains(StyleMarker)) return text;
            var sb = new StringBuilder();
            foreach (var line in text.Split('\n'))
            {
                if (line.Contains(StyleMarker)) continue;
                if (sb.Length > 0) sb.Append('\n');
                sb.Append(line);
            }
            return sb.ToString();
        }

        // v1.2.12: instant strip hook for 环缘水 — the visual effects vanish the moment the pawn
        // drinks it, so the persona-box line should too (a 5s stale window reads as "didn't work").
        // Removal is UNCONDITIONAL on suppression state: the potion's whole purpose is clearing,
        // and in the XML doer order the SpeechCalm hediff may not be applied yet when this runs.
        // No re-add risk: while SpeechCalm is active TraitEffectsSuppressed keeps the 5s scan
        // from writing the block back; after it expires the scan restores the style for trait holders.
        public static void StripStyleNow(Pawn pawn)
        {
            try
            {
                if (pawn == null) return;
                if (_personaDef == null) _personaDef = DefDatabase<HediffDef>.GetNamedSilentFail(PersonaHediffDefName);
                if (_personaDef == null) return;
                var persona = pawn.health?.hediffSet?.GetFirstHediffOfDef(_personaDef, false) as RimTalk.Data.Hediff_Persona;
                if (persona == null) return;
                string current = persona.Personality ?? "";
                if (!current.Contains(StyleMarker)) return;
                persona.Personality = RemoveBlock(current);
                Log.Message("[RTDC 状态] 环缘水生效，已立即从人格设定移除说话风格: " + pawn.LabelShortCap);
            }
            catch { }
        }
    }

    // ===== v1.2.06: BUBBLE PRE-WRAP SANITIZER ("0555FFF" leak fix) =====
    // RimTalk v1.4.4's SpeechBubble.ComputeDimensions(Single) wraps the RAW Text field char-by-char
    // via PreWrapText, which is TAG-BLIND: it happily inserts '\n' INSIDE "<color=#0555FFFA>",
    // and Unity then renders the split tag as visible hex text (player report "有bug显示0555FFF").
    // AI models can also echo broken tags ("<color=#0555FF" without '>') straight into their reply.
    // Fix: prefix ComputeDimensions(float) — strip ALL rich tags (well-formed AND broken) from the
    // Text field before the original method measures/wraps it. Our own colorization writes to
    // WrappedText AFTER wrapping (Patch_RimTalkSpeechBubbleDrawer on DrawBubbles), so nothing of
    // ours is ever fed through PreWrapText; only AI garbage dies here.
    public static class Patch_SpeechBubble_ComputeDimensions
    {
        private static FieldInfo _textField;

        public static void Prefix(object __instance)
        {
            if (DynamicColorMod.settings == null) return;
            try
            {
                if (_textField == null)
                {
                    _textField = AccessTools.Field(__instance.GetType(), "Text");
                    if (_textField == null) return;
                }
                string raw = _textField.GetValue(__instance) as string;
                if (string.IsNullOrEmpty(raw)) return;
                if (raw.IndexOf('<') < 0) return; // fast path: plain text, nothing to strip

                string cleaned = DynamicColorMod.StripTagsCached(raw);
                cleaned = DynamicColorMod.SanitizeBrokenTags(cleaned);
                if (cleaned != raw)
                    _textField.SetValue(__instance, cleaned);
            }
            catch { }
        }
    }

    public static class Patch_TalkService_CreateInteraction
    {
        private static PropertyInfo _propTalkName;
        private static PropertyInfo _propTalkText;
        private static PropertyInfo _propTalkId;
        private static PropertyInfo _propTargetName;
        private static PropertyInfo _propTargetPawn;
        private static PropertyInfo _propParentTalkId;

        public static void Postfix(Pawn pawn, object talk)
        {
            if (pawn == null || talk == null) return;
            if (DynamicColorMod.settings == null || !DynamicColorMod.settings.isGlobalEnabled) return;

            try
            {
                Type t = talk.GetType();
                if (_propTalkName == null) _propTalkName = AccessTools.Property(t, "Name");
                if (_propTalkText == null) _propTalkText = AccessTools.Property(t, "Text");
                if (_propTalkId == null) _propTalkId = AccessTools.Property(t, "Id");
                if (_propTargetName == null) _propTargetName = AccessTools.Property(t, "TargetName");
                if (_propTargetPawn == null) _propTargetPawn = AccessTools.Property(t, "TargetPawn");
                if (_propParentTalkId == null) _propParentTalkId = AccessTools.Property(t, "ParentTalkId");

                Guid talkId = Guid.Empty;
                if (_propTalkId != null) talkId = (Guid)_propTalkId.GetValue(talk);

                string pawnName = _propTalkName?.GetValue(talk) as string ?? pawn.LabelShort;
                string rawDialogue = _propTalkText?.GetValue(talk) as string ?? "";
                string targetName = _propTargetName?.GetValue(talk) as string;
                Pawn targetPawn = _propTargetPawn?.GetValue(talk) as Pawn;
                Guid parentTalkId = _propParentTalkId != null ? (Guid)_propParentTalkId.GetValue(talk) : Guid.Empty;

                RecordTalkTurn(pawn, pawnName, rawDialogue, targetName, targetPawn, talkId, parentTalkId);
            }
            catch (Exception) { }
        }

        // Shared turn recorder used by BOTH the CreateInteraction postfix and the ConsumeTalk postfix —
        // whichever fires first records the turn; the other is deduped by talkId. Resolves the
        // directional target with priority: 1. TargetPawn (RimTalk-resolved) 2. TargetName 3. ParentTalkId
        // reply chain. Monologues (empty/self target) get hasKnownTarget=false so they NEVER fall back
        // to the previous speaker.
        internal static void RecordTalkTurn(Pawn pawn, string pawnName, string rawDialogue, string targetName, Pawn targetPawn, Guid talkId, Guid parentTalkId)
        {
            if (pawn == null) return;
            if (DynamicColorMod.settings == null || !DynamicColorMod.settings.isGlobalEnabled) return;

            try
            {
                if (talkId != Guid.Empty && !DynamicColorMod.RecordedTalkIds.Add(talkId)) return;
                if (string.IsNullOrEmpty(pawnName)) pawnName = pawn.LabelShort;
                if (string.IsNullOrEmpty(rawDialogue)) return;

                // ===== DIRECTIONAL TARGET RESOLUTION (priority order) =====
                string cleanSpeaker = DynamicColorMod.StripTagsTrimmedCached(pawnName);
                string cleanTarget = string.IsNullOrEmpty(targetName) ? "" : DynamicColorMod.StripTagsTrimmedCached(targetName);

                bool hasKnownTarget = false;
                Pawn recipientPawn = null;

                if (!string.IsNullOrEmpty(cleanTarget) && cleanTarget != cleanSpeaker)
                {
                    hasKnownTarget = true;
                    recipientPawn = targetPawn;
                    if (recipientPawn == null)
                        recipientPawn = DynamicColorMod.FindPawnByName(targetName);
                }
                else if (parentTalkId != Guid.Empty)
                {
                    // Deterministic reply chain: this turn replies to a known previous turn.
                    for (int i = DynamicColorMod.SessionHistory.Count - 1; i >= 0; i--)
                    {
                        var hist = DynamicColorMod.SessionHistory[i];
                        if (hist != null && hist.TalkId == parentTalkId)
                        {
                            recipientPawn = hist.SpeakerPawn;
                            targetName = hist.PawnName;
                            hasKnownTarget = recipientPawn != null || !string.IsNullOrEmpty(targetName);
                            break;
                        }
                    }
                }
                else
                {
                    // Empty target or target == speaker (monologue): explicitly no target.
                    hasKnownTarget = false;
                    targetName = null;
                }

                // Central self-target check (covers multi-turn monologues whose ParentTalkId chain
                // resolves back to the speaker itself): a self-recipient IS a monologue.
                if (recipientPawn == pawn)
                {
                    hasKnownTarget = false;
                    recipientPawn = null;
                    targetName = null;
                }

                // TEMP DIAG removed (v1.2.04): record layer verified against live logs.

                DynamicColorMod.RecordToSessionHistory(pawn, pawnName, rawDialogue, recipientPawn, targetName, talkId, hasKnownTarget);
            }
            catch (Exception) { }
        }
    }

    // ===== CONSUME-TIME RECORDER =====
    // RimTalk consumes a queued talk (removes it from TalkResponses and sets SpokenTick on its ApiLog)
    // inside ConsumeTalk — which the game UI can trigger through PlayLog/GetTalk BEFORE DisplayTalk
    // reaches CreateInteraction for that turn. Without this postfix the overlay row displays while the
    // turn is still unrecorded (match fails -> no arrow). Recording at consume-time closes that window;
    // the CreateInteraction-side recording is deduped by talkId.
    public static class Patch_TalkService_ConsumeTalk
    {
        private static PropertyInfo _propStatePawn;
        private static PropertyInfo _propRespId;
        private static PropertyInfo _propRespText;
        private static PropertyInfo _propRespTargetName;
        private static PropertyInfo _propRespTargetPawn;
        private static PropertyInfo _propRespParentTalkId;

        public static void Postfix(object pawnState, object __result)
        {
            if (DynamicColorMod.settings == null || !DynamicColorMod.settings.isGlobalEnabled) return;
            if (pawnState == null || __result == null) return;

            try
            {
                Type stateType = pawnState.GetType();
                Type respType = __result.GetType();
                if (_propStatePawn == null) _propStatePawn = AccessTools.Property(stateType, "Pawn");
                if (_propRespId == null) _propRespId = AccessTools.Property(respType, "Id");
                if (_propRespText == null) _propRespText = AccessTools.Property(respType, "Text");
                if (_propRespTargetName == null) _propRespTargetName = AccessTools.Property(respType, "TargetName");
                if (_propRespTargetPawn == null) _propRespTargetPawn = AccessTools.Property(respType, "TargetPawn");
                if (_propRespParentTalkId == null) _propRespParentTalkId = AccessTools.Property(respType, "ParentTalkId");

                Pawn pawn = _propStatePawn?.GetValue(pawnState) as Pawn;
                if (pawn == null) return;

                Guid talkId = Guid.Empty;
                if (_propRespId != null) talkId = (Guid)_propRespId.GetValue(__result);
                if (talkId == Guid.Empty) return; // failsafe dummy response

                string text = _propRespText?.GetValue(__result) as string;
                if (string.IsNullOrEmpty(text)) return;

                string targetName = _propRespTargetName?.GetValue(__result) as string;
                Pawn targetPawn = _propRespTargetPawn?.GetValue(__result) as Pawn;
                Guid parentTalkId = Guid.Empty;
                if (_propRespParentTalkId != null) parentTalkId = (Guid)_propRespParentTalkId.GetValue(__result);

                Patch_TalkService_CreateInteraction.RecordTalkTurn(pawn, pawn.LabelShort, text, targetName, targetPawn, talkId, parentTalkId);
            }
            catch (Exception) { }
        }
    }

    public static class Patch_CustomDialogueService_ExecuteDialogue
    {
        private static MethodInfo _methodGetPlayer;
        // Dedup guard: RimTalk's 4-arg ExecuteDialogue overload forwards to the 5-arg core method, so both
        // postfixes fire for one player message. Remember the last processed (initiator, message, recipient)
        // for the current frame and skip the duplicate — prevents the same message entering SessionHistory twice.
        private static string _lastDedupKey;
        private static int _lastDedupFrame = -1;

        public static void Postfix(Pawn initiator, Pawn recipient, string message)
        {
            if (initiator == null || string.IsNullOrEmpty(message)) return;
            if (DynamicColorMod.settings == null || !DynamicColorMod.settings.isGlobalEnabled) return;

            try
            {
                if (_methodGetPlayer == null)
                {
                    Type cacheType = AccessTools.TypeByName("RimTalk.Data.Cache");
                    if (cacheType != null)
                        _methodGetPlayer = AccessTools.Method(cacheType, "GetPlayer");
                }

                Pawn playerPawn = _methodGetPlayer?.Invoke(null, null) as Pawn;
                if (playerPawn != initiator) return;

                string recipientKey = recipient == null ? "0" : recipient.GetUniqueLoadID();
                string dedupKey = initiator.GetUniqueLoadID() + "|" + recipientKey + "|" + message;
                int frame = Time.frameCount;
                if (_lastDedupKey == dedupKey && _lastDedupFrame == frame) return;
                _lastDedupKey = dedupKey;
                _lastDedupFrame = frame;

                string pawnName = initiator.LabelShort ?? "Player";
                string recipientName = recipient?.LabelShort;

                // Player messages have an explicit recipient (direct talk) or none (announcement) —
                // never let the record-layer guess one chronologically.
                bool hasKnownTarget = recipient != null || !string.IsNullOrEmpty(recipientName);
                DynamicColorMod.RecordToSessionHistory(initiator, pawnName, message, recipient, recipientName, default, hasKnownTarget);
            }
            catch (Exception) { }
        }
    }

    public static class Patch_Bubbles_Bubble_Draw
    {
        public static void Prefix(object __instance)
        {
            DynamicColorMod.CurrentProcessingPawn = null;
            DynamicColorMod.CurrentRecipientPawn = null;
            DynamicColorMod.IsDrawingBubble = false;
            if (__instance == null) return;

            List<Pawn> found = new List<Pawn>();
            foreach (FieldInfo field in DynamicColorMod.BubblePawnFields)
            {
                try
                {
                    Pawn p = field.GetValue(__instance) as Pawn;
                    if (p != null && !found.Contains(p)) found.Add(p);
                }
                catch { }
            }

            if (found.Count > 0)
            {
                DynamicColorMod.CurrentProcessingPawn = found[0];
                if (found.Count > 1) DynamicColorMod.CurrentRecipientPawn = found[1];
            }

            if (DynamicColorMod.CurrentProcessingPawn != null)
            {
                Pawn p = DynamicColorMod.CurrentProcessingPawn;
                bool enabled = true;
                if (p.IsPrisoner && !DynamicColorMod.settings.enableForPrisoners) enabled = false;
                else if (p.IsSlave && !DynamicColorMod.settings.enableForSlaves) enabled = false;
                else if (p.HostileTo(Faction.OfPlayer) && !DynamicColorMod.settings.enableForEnemies) enabled = false;
                else if (p.Faction != null && !p.Faction.IsPlayer && !p.HostileTo(Faction.OfPlayer) && !DynamicColorMod.settings.enableForFriendlies) enabled = false;
                if (!enabled) return;
            }
            DynamicColorMod.IsDrawingBubble = true;
            DynamicColorMod.lastBubbleFrame = Time.frameCount;
        }

        public static void Postfix()
        {
            DynamicColorMod.IsDrawingBubble = false;
            DynamicColorMod.CurrentProcessingPawn = null;
            DynamicColorMod.CurrentRecipientPawn = null;
        }
    }

    public static class Patch_Bubbles_Bubble_GetText
    {
        public static void Postfix(ref string __result)
        {
            if (DynamicColorMod.IsDrawingBubble && DynamicColorMod.settings.enableBubblesSync && !string.IsNullOrEmpty(__result))
            {
                __result = DynamicColorMod.ColorizeString(__result);
            }
        }
    }

    public static class Patch_CommonTranspiler
    {
        public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var methodLabel = AccessTools.Method(typeof(Widgets), nameof(Widgets.Label), new Type[] { typeof(Rect), typeof(string) });
            var methodColorize = AccessTools.Method(typeof(DynamicColorMod), nameof(DynamicColorMod.ColorizeStringForBubbles));
            foreach (var instruction in instructions)
            {
                if (instruction.Calls(methodLabel)) yield return new CodeInstruction(OpCodes.Call, methodColorize);
                yield return instruction;
            }
        }
    }

    public class IngestionOutcomeDoer_RemoveRimTalkEffects : IngestionOutcomeDoer
    {
        protected override void DoIngestionOutcomeSpecial(Pawn pawn, Thing ingested, int ingestedCount)
        {
            if (pawn == null || pawn.health == null) return;
            bool removed = false;
            Hediff rainbow = pawn.health.hediffSet.GetFirstHediffOfDef(HediffDef.Named(DynamicColorMod.RainbowHediffDefName));
            if (rainbow != null) { pawn.health.RemoveHediff(rainbow); removed = true; }
            Hediff blackWhite = pawn.health.hediffSet.GetFirstHediffOfDef(HediffDef.Named(DynamicColorMod.BlackWhiteHediffDefName));
            if (blackWhite != null) { pawn.health.RemoveHediff(blackWhite); removed = true; }
            // v1.2.12: also clear the persona-box style line RIGHT NOW (don't wait for the next
            // 5s PersonaStyleSync scan) so the personality UI matches the vanished visual effects.
            PersonaStyleSync.StripStyleNow(pawn);
            if (removed) Messages.Message($"{pawn.LabelShort} " + "RTDC_DrinkSoup".Translate(), pawn, MessageTypeDefOf.PositiveEvent);
        }
    }

    [HarmonyPatch(typeof(Game), "FinalizeInit")]
    public static class Patch_Game_FinalizeInit
    {
        static void Postfix()
        {
            DynamicColorMod.ClearSessionHistory();
            DynamicColorMod.filterPawnName = "All";
            DynamicColorMod.filterDimMode = true;
            DynamicColorMod.logViewerScrollPos = Vector2.zero;
            if (DynamicColorMod.settings != null) DynamicColorMod.settings.RebuildCache();
            DynamicColorMod.ApplyTabVisibility();
        }
    }
}