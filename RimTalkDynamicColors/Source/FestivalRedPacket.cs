using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using UnityEngine.Networking;
using Verse;

namespace Maiya.FestivalRedPacket
{
    // ============================================================
    // 节日红包（元旦、春节）
    // 这份文件会在所有接入模组中保持完全一致，可整份复制。
    // 跨模组只通过统一命名空间、类名、标记方法、字段名和方法名反射识别，
    // 不直接引用其他模组的 DLL。修改字段或方法名时必须同步所有模组。
    // ============================================================
    public class GameComponent_FestivalRedPacket : GameComponent
    {
        public const string FestivalRedPacketMarker = "Maiya.FestivalRedPacket.v1";

        // 存档字段：当天已发放的本地日期（yyyy-MM-dd）和执行模组，跨模组通过反射读写。
        public string festivalRedPacketLastSentDate = "";
        public string festivalRedPacketLastSentSender = "";

        private int festivalRedPacketFrameCounter = 125;

        public GameComponent_FestivalRedPacket(Game game)
        {
        }

        public string FestivalRedPacket_GetMarker()
        {
            return FestivalRedPacketMarker;
        }

        public string FestivalRedPacket_GetSentDate()
        {
            return festivalRedPacketLastSentDate ?? "";
        }

        public string FestivalRedPacket_GetSender()
        {
            return festivalRedPacketLastSentSender ?? "";
        }

        public void FestivalRedPacket_ApplySentInfo(string date, string sender)
        {
            festivalRedPacketLastSentDate = date ?? "";
            festivalRedPacketLastSentSender = sender ?? "";
        }

        public void FestivalRedPacket_ApplySentDate(string date)
        {
            festivalRedPacketLastSentDate = date ?? "";
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref festivalRedPacketLastSentDate, "festivalRedPacketLastSentDate", "");
            Scribe_Values.Look(ref festivalRedPacketLastSentSender, "festivalRedPacketLastSentSender", "");
            if (festivalRedPacketLastSentDate == null)
            {
                festivalRedPacketLastSentDate = "";
            }
            if (festivalRedPacketLastSentSender == null)
            {
                festivalRedPacketLastSentSender = "";
            }
        }

        public override void LoadedGame()
        {
            base.LoadedGame();
            ResetFestivalRedPacketSession();
        }

        public override void StartedNewGame()
        {
            base.StartedNewGame();
            ResetFestivalRedPacketSession();
        }

        private void ResetFestivalRedPacketSession()
        {
            festivalRedPacketLastSentDate = festivalRedPacketLastSentDate ?? "";
            festivalRedPacketFrameCounter = 125;
            FestivalRedPacketManager.BeginSession();
        }

        public override void GameComponentTick()
        {
            base.GameComponentTick();
            festivalRedPacketFrameCounter++;
            if (festivalRedPacketFrameCounter < 125)
            {
                return;
            }
            festivalRedPacketFrameCounter = 0;

            try
            {
                string today;
                if (FestivalRedPacketManager.CheckAndTrySend(this, out today))
                {
                    festivalRedPacketLastSentDate = today;
                }
            }
            catch (Exception ex)
            {
                FestivalRedPacketManager.WarnOnce("检查或发放节日红包时出现异常: " + ex.Message);
            }
        }
    }

    internal static class FestivalRedPacketReflection
    {
        public static List<object> FindMatchingComponents()
        {
            List<object> result = new List<object>();
            try
            {
                if (Current.Game != null)
                {
                    AddComponents(Current.Game.components, result);
                }
            }
            catch
            {
            }
            try
            {
                if (Find.World != null)
                {
                    AddComponents(Find.World.components, result);
                }
            }
            catch
            {
            }
            return result;
        }

        private static void AddComponents(IEnumerable components, List<object> result)
        {
            if (components == null)
            {
                return;
            }
            foreach (object component in components)
            {
                if (component == null)
                {
                    continue;
                }
                if (IsFestivalRedPacketComponent(component))
                {
                    result.Add(component);
                }
            }
        }

        private static bool IsFestivalRedPacketComponent(object component)
        {
            try
            {
                Type type = component.GetType();
                MethodInfo[] methods = type.GetMethods(BindingFlags.Public | BindingFlags.Instance);
                for (int i = 0; i < methods.Length; i++)
                {
                    MethodInfo method = methods[i];
                    if (method.Name != "FestivalRedPacket_GetMarker")
                    {
                        continue;
                    }
                    if (method.GetParameters().Length != 0 || method.ReturnType != typeof(string))
                    {
                        continue;
                    }
                    object value = method.Invoke(component, null);
                    if (string.Equals(value as string, GameComponent_FestivalRedPacket.FestivalRedPacketMarker, StringComparison.Ordinal))
                    {
                        return true;
                    }
                }
            }
            catch
            {
            }
            return false;
        }

        public static bool HasAnySentDate(List<object> components, string date)
        {
            if (components == null || string.IsNullOrEmpty(date))
            {
                return false;
            }
            for (int i = 0; i < components.Count; i++)
            {
                string sentDate = GetSentDate(components[i]);
                if (string.Equals(sentDate, date, StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }

        public static string GetSenderForDate(List<object> components, string date)
        {
            if (components == null || string.IsNullOrEmpty(date))
            {
                return "";
            }
            for (int i = 0; i < components.Count; i++)
            {
                if (!string.Equals(GetSentDate(components[i]), date, StringComparison.Ordinal))
                {
                    continue;
                }
                string sender = GetSender(components[i]);
                if (!string.IsNullOrEmpty(sender))
                {
                    return sender;
                }
            }
            return "";
        }

        private static string GetSentDate(object component)
        {
            try
            {
                Type type = component.GetType();
                FieldInfo field = type.GetField(
                    "festivalRedPacketLastSentDate",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (field != null && field.FieldType == typeof(string))
                {
                    return (field.GetValue(component) as string) ?? "";
                }
                MethodInfo method = FindMethod(type, "FestivalRedPacket_GetSentDate", 0);
                if (method != null)
                {
                    return (method.Invoke(component, null) as string) ?? "";
                }
            }
            catch
            {
            }
            return "";
        }

        private static string GetSender(object component)
        {
            try
            {
                Type type = component.GetType();
                FieldInfo field = type.GetField(
                    "festivalRedPacketLastSentSender",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (field != null && field.FieldType == typeof(string))
                {
                    return (field.GetValue(component) as string) ?? "";
                }
                MethodInfo method = FindMethod(type, "FestivalRedPacket_GetSender", 0);
                if (method != null)
                {
                    return (method.Invoke(component, null) as string) ?? "";
                }
            }
            catch
            {
            }
            return "";
        }

        public static void MarkAllComponents(List<object> components, string date, string sender)
        {
            if (components == null)
            {
                return;
            }
            for (int i = 0; i < components.Count; i++)
            {
                object component = components[i];
                try
                {
                    Type type = component.GetType();
                    MethodInfo applyInfo = FindMethod(type, "FestivalRedPacket_ApplySentInfo", 2);
                    if (applyInfo != null)
                    {
                        applyInfo.Invoke(component, new object[] { date, sender });
                    }
                    else
                    {
                        MethodInfo applyDate = FindMethod(type, "FestivalRedPacket_ApplySentDate", 1);
                        if (applyDate != null)
                        {
                            applyDate.Invoke(component, new object[] { date });
                        }
                        else
                        {
                            SetStringField(type, component, "festivalRedPacketLastSentDate", date);
                        }
                        SetStringField(type, component, "festivalRedPacketLastSentSender", sender);
                    }
                }
                catch
                {
                }
            }
        }

        private static void SetStringField(Type type, object component, string fieldName, string value)
        {
            try
            {
                FieldInfo field = type.GetField(
                    fieldName,
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (field != null && field.FieldType == typeof(string) && !field.IsInitOnly)
                {
                    field.SetValue(component, value ?? "");
                }
            }
            catch
            {
            }
        }

        private static MethodInfo FindMethod(Type type, string name, int parameterCount)
        {
            MethodInfo[] methods = type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            for (int i = 0; i < methods.Length; i++)
            {
                MethodInfo method = methods[i];
                if (method.Name != name)
                {
                    continue;
                }
                ParameterInfo[] parameters = method.GetParameters();
                if (parameters.Length != parameterCount)
                {
                    continue;
                }
                bool allStrings = true;
                for (int j = 0; j < parameters.Length; j++)
                {
                    if (parameters[j].ParameterType != typeof(string))
                    {
                        allStrings = false;
                        break;
                    }
                }
                if (allStrings)
                {
                    return method;
                }
            }
            return null;
        }
    }

    public class ChoiceLetter_FestivalRedPacket : ChoiceLetter
    {
        public string eventId = "";
        public string thingDefName = "";
        public int amount;
        public float referenceValue;
        public string senderMod = "";
        public string eventDate = "";
        public List<string> extraThingDefNames = new List<string>();
        public List<int> extraAmounts = new List<int>();

        public override bool CanDismissWithRightClick
        {
            get { return false; }
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref eventId, "festivalRedPacketEventId", "");
            Scribe_Values.Look(ref thingDefName, "festivalRedPacketThingDefName", "");
            Scribe_Values.Look(ref amount, "festivalRedPacketAmount", 0);
            Scribe_Values.Look(ref referenceValue, "festivalRedPacketReferenceValue", 0f);
            Scribe_Values.Look(ref senderMod, "festivalRedPacketSenderMod", "");
            Scribe_Values.Look(ref eventDate, "festivalRedPacketEventDate", "");
            Scribe_Collections.Look(ref extraThingDefNames, "festivalRedPacketExtraThingDefNames", LookMode.Value);
            Scribe_Collections.Look(ref extraAmounts, "festivalRedPacketExtraAmounts", LookMode.Value);
            if (extraThingDefNames == null)
            {
                extraThingDefNames = new List<string>();
            }
            if (extraAmounts == null)
            {
                extraAmounts = new List<int>();
            }
        }

        public override IEnumerable<DiaOption> Choices
        {
            get
            {
                if (ArchivedOnly)
                {
                    yield return Option_Close;
                    yield break;
                }

                DiaOption accept = new DiaOption("AcceptButton".Translate());
                string blockReason = FestivalRedPacketManager.GetChoiceLetterAcceptBlockReason(this);
                if (!string.IsNullOrEmpty(blockReason))
                {
                    accept.Disable(blockReason);
                }
                else
                {
                    accept.action = delegate
                    {
                        if (FestivalRedPacketManager.TryAcceptChoiceLetter(this))
                        {
                            Find.LetterStack.RemoveLetter(this);
                        }
                    };
                    accept.resolveTree = true;
                }
                yield return accept;

                DiaOption reject = new DiaOption("RejectLetter".Translate());
                reject.action = delegate
                {
                    FestivalRedPacketManager.RejectChoiceLetter(this);
                    Find.LetterStack.RemoveLetter(this);
                };
                reject.resolveTree = true;
                yield return reject;
            }
        }
    }

    [StaticConstructorOnStartup]
    internal static class FestivalRedPacketStartup
    {
        static FestivalRedPacketStartup()
        {
            FestivalRedPacketManager.EnsureChoiceLetterDefRegistered();
        }
    }

    internal static class FestivalRedPacketManager
    {
        private const string ConfigUrl =
            "https://gist.githubusercontent.com/Maiya0126/00e3f8abedd00f8d2c514b7375d4029f/raw/festival_red_packet_config.json";
        private const string CacheFileName = "Maiya_FestivalRedPacket_Config.json";
        private const double FetchWaitSeconds = 8.0;
        private const string LogPrefix = "[FestivalRedPacket] ";
        private const string ChoiceLetterDefNamePrefix = "Maiya_FestivalRedPacket_ChoiceLetter_";
        private static readonly string ChoiceLetterDefName = BuildChoiceLetterDefName();

        private sealed class FetchState
        {
            public volatile bool Done;
            public string Raw;
            public string Error;
            public DateTime StartedUtc;
        }

        private static readonly HashSet<string> warnedMessages = new HashSet<string>(StringComparer.Ordinal);
        private static readonly HashSet<string> loggedStatuses = new HashSet<string>(StringComparer.Ordinal);
        private static readonly HashSet<string> TopLevelFields;
        private static readonly HashSet<string> QuantityFields;
        private static readonly HashSet<string> EventFields;
        private static readonly HashSet<string> RewardFields;

        private static FestivalRedPacketConfig activeConfig;
        private static FestivalRedPacketConfig cachedConfig;
        private static bool sessionInitialized;
        private static bool configReady;
        private static FetchState currentFetch;

        static FestivalRedPacketManager()
        {
            TopLevelFields = MakeFieldSet("version", "quantityOptions", "rewards", "bonusRewards", "events");
            QuantityFields = MakeFieldSet("amount", "weight");
            EventFields = MakeFieldSet(
                "id", "dates", "title_zh", "body_zh", "dropLine_zh",
                "title_en", "body_en", "dropLine_en", "letterOnly",
                "quantityOptions", "rewards", "grantAllBonus", "bonusRewards");
            RewardFields = MakeFieldSet("thingDef", "weight", "quantityOptions", "optional");
        }

        private static HashSet<string> MakeFieldSet(params string[] fields)
        {
            return new HashSet<string>(fields, StringComparer.Ordinal);
        }

        public static void BeginSession()
        {
            activeConfig = null;
            cachedConfig = null;
            sessionInitialized = false;
            configReady = false;
            currentFetch = null;
            warnedMessages.Clear();
            loggedStatuses.Clear();
        }

        private static string DescribeComponent(object component)
        {
            try
            {
                if (component == null)
                {
                    return "未知模组";
                }
                Type type = component.GetType();
                string assemblyName = GetAssemblySimpleName(type);
                string modName = TryFindModName(type);
                if (!string.IsNullOrEmpty(modName))
                {
                    return modName + "（" + assemblyName + "）";
                }
                return string.IsNullOrEmpty(assemblyName) ? "未知模组" : assemblyName;
            }
            catch
            {
                return "未知模组";
            }
        }

        private static string GetAssemblySimpleName(Type type)
        {
            if (type == null)
            {
                return "";
            }
            string fullName = type.AssemblyQualifiedName ?? "";
            if (string.IsNullOrEmpty(fullName))
            {
                return type.FullName ?? "";
            }
            string[] parts = fullName.Split(',');
            return parts.Length > 1 ? parts[1].Trim() : fullName;
        }

        private static object GetPropertyValue(object target, string propertyName)
        {
            if (target == null || string.IsNullOrEmpty(propertyName))
            {
                return null;
            }
            try
            {
                PropertyInfo property = target.GetType().GetProperty(
                    propertyName,
                    BindingFlags.Public | BindingFlags.Instance);
                return property != null ? property.GetValue(target, null) : null;
            }
            catch
            {
                return null;
            }
        }

        private static string TryFindModName(Type componentType)
        {
            try
            {
                Type loadedModManagerType = Type.GetType("RimWorld.LoadedModManager, Assembly-CSharp");
                if (loadedModManagerType == null)
                {
                    return "";
                }
                PropertyInfo modsProperty = loadedModManagerType.GetProperty(
                    "RunningModsListForReading",
                    BindingFlags.Public | BindingFlags.Static);
                if (modsProperty == null)
                {
                    return "";
                }
                object modsObject = modsProperty.GetValue(null, null);
                IEnumerable mods = modsObject as IEnumerable;
                if (mods == null)
                {
                    return "";
                }
                PropertyInfo assemblyProperty = typeof(Type).GetProperty(
                    "Assembly",
                    BindingFlags.Public | BindingFlags.Instance);
                object componentAssembly = assemblyProperty != null
                    ? assemblyProperty.GetValue(componentType, null)
                    : null;
                if (componentAssembly == null)
                {
                    return "";
                }
                foreach (object mod in mods)
                {
                    if (mod == null)
                    {
                        continue;
                    }
                    object assemblies = GetPropertyValue(mod, "assemblies");
                    object loadedAssemblies = GetPropertyValue(assemblies, "loadedAssemblies");
                    IEnumerable loaded = loadedAssemblies as IEnumerable;
                    if (loaded == null)
                    {
                        continue;
                    }
                    bool matched = false;
                    foreach (object loadedAssembly in loaded)
                    {
                        if (ReferenceEquals(loadedAssembly, componentAssembly))
                        {
                            matched = true;
                            break;
                        }
                    }
                    if (!matched)
                    {
                        continue;
                    }
                    string modName = Convert.ToString(GetPropertyValue(mod, "Name"));
                    if (string.IsNullOrEmpty(modName))
                    {
                        modName = Convert.ToString(GetPropertyValue(mod, "PackageIdPlayerFacing"));
                    }
                    if (string.IsNullOrEmpty(modName))
                    {
                        modName = Convert.ToString(GetPropertyValue(mod, "PackageId"));
                    }
                    return modName ?? "";
                }
            }
            catch
            {
            }
            return "";
        }

        private static void LogStatusOnce(
            GameComponent_FestivalRedPacket self,
            string today,
            string stateKey,
            string message)
        {
            try
            {
                string componentKey = self != null && self.GetType() != null
                    ? (self.GetType().AssemblyQualifiedName ?? self.GetType().FullName ?? "unknown")
                    : "unknown";
                string key = componentKey + "|" + (today ?? "") + "|" + (stateKey ?? "");
                if (!loggedStatuses.Add(key))
                {
                    return;
                }
                Log.Message(LogPrefix + message);
            }
            catch
            {
            }
        }

        private static bool ReportPending(
            GameComponent_FestivalRedPacket self,
            string today,
            string modName,
            string code,
            string detail)
        {
            LogStatusOnce(
                self,
                today,
                "pending:" + code,
                "暂缓：" + modName + " " + today + " " + detail + "，稍后重试");
            return false;
        }

        public static void WarnOnce(string message)
        {
            if (string.IsNullOrEmpty(message))
            {
                return;
            }
            if (!warnedMessages.Add(message))
            {
                return;
            }
            try
            {
                Log.Warning(LogPrefix + message);
            }
            catch
            {
            }
        }

        public static bool CheckAndTrySend(GameComponent_FestivalRedPacket self, out string today)
        {
            today = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            string modName = DescribeComponent(self);
            try
            {
                if (!EnsureConfigReady())
                {
                    return false;
                }
                if (activeConfig == null)
                {
                    return false;
                }
                FestivalRedPacketEventConfig eventConfig = activeConfig.FindEventForDate(today);
                if (eventConfig == null)
                {
                    LogStatusOnce(
                        self,
                        today,
                        "nonfestival",
                        "跳过：" + modName + " 今天" + today + "不是节日");
                    return false;
                }

                List<object> components = FestivalRedPacketReflection.FindMatchingComponents();
                if (FestivalRedPacketReflection.HasAnySentDate(components, today))
                {
                    string sender = FestivalRedPacketReflection.GetSenderForDate(components, today);
                    if (string.IsNullOrEmpty(sender))
                    {
                        sender = "其他已加载模组";
                    }
                    LogStatusOnce(
                        self,
                        today,
                        "already",
                        "已跳过：" + modName + " " + today + " 已由" + sender + "发放");
                    return false;
                }

                string sendSummary;
                if (!TrySendRedPacket(eventConfig, today, components, self, modName, out sendSummary))
                {
                    return false;
                }
                LogStatusOnce(
                    self,
                    today,
                    "executed",
                    "已执行：" + modName + " " + today + "，" + eventConfig.id + "，" + sendSummary);
                return true;
            }
            catch (Exception ex)
            {
                WarnOnce("触发节日红包失败: " + ex.Message);
                return false;
            }
        }

        private static bool EnsureConfigReady()
        {
            if (!sessionInitialized)
            {
                sessionInitialized = true;
                cachedConfig = TryLoadCachedConfig();
                StartFetchFromGist();
            }

            if (configReady)
            {
                return true;
            }

            FetchState state = currentFetch;
            if (state != null)
            {
                if (!state.Done)
                {
                    double elapsed = (DateTime.UtcNow - state.StartedUtc).TotalSeconds;
                    if (elapsed < FetchWaitSeconds)
                    {
                        return false;
                    }
                    currentFetch = null;
                    WarnOnce("读取在线配置超时，使用本地配置缓存或内置默认配置。");
                }
                else
                {
                    currentFetch = null;
                    if (!string.IsNullOrEmpty(state.Error))
                    {
                        WarnOnce("读取在线配置失败(" + state.Error + ")，使用本地配置缓存或内置默认配置。");
                    }
                    else if (string.IsNullOrEmpty(state.Raw))
                    {
                        WarnOnce("在线配置内容为空，使用本地配置缓存或内置默认配置。");
                    }
                    else
                    {
                        FestivalRedPacketConfig parsed;
                        if (TryBuildConfig(state.Raw, out parsed))
                        {
                            activeConfig = parsed;
                            configReady = true;
                            SaveCache(state.Raw);
                            return true;
                        }
                        WarnOnce("在线配置校验失败，使用本地配置缓存或内置默认配置。");
                    }
                }
            }

            if (activeConfig == null)
            {
                if (cachedConfig != null)
                {
                    activeConfig = cachedConfig;
                }
                else
                {
                    activeConfig = BuildDefaultConfig();
                }
            }
            configReady = true;
            return true;
        }

        private static void StartFetchFromGist()
        {
            FetchState state = new FetchState();
            state.StartedUtc = DateTime.UtcNow;
            currentFetch = state;

            string url = ConfigUrl;
            url += (url.IndexOf('?') >= 0 ? "&" : "?") + "t=" +
                DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);

            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    state.Raw = DownloadGistConfig(url);
                }
                catch (Exception ex)
                {
                    state.Error = ex.Message;
                }
                state.Done = true;
            });
        }

        private static string DownloadGistConfig(string url)
        {
            using (UnityWebRequest request = new UnityWebRequest(url, "GET"))
            {
                request.downloadHandler = new DownloadHandlerBuffer();
                request.timeout = 6;
                request.SetRequestHeader("Cache-Control", "no-cache");
                UnityWebRequestAsyncOperation operation = request.SendWebRequest();
                DateTime startUtc = DateTime.UtcNow;
                while (!operation.isDone)
                {
                    Thread.Sleep(50);
                    if ((DateTime.UtcNow - startUtc).TotalSeconds > FetchWaitSeconds)
                    {
                        request.Abort();
                        throw new TimeoutException("请求超时");
                    }
                }
                if (request.result != UnityWebRequest.Result.Success)
                {
                    throw new Exception("HTTP " + request.responseCode.ToString(CultureInfo.InvariantCulture));
                }
                return request.downloadHandler != null ? request.downloadHandler.text : "";
            }
        }

        private static string GetCachePath()
        {
            return Path.Combine(GenFilePaths.ConfigFolderPath, CacheFileName);
        }

        private static FestivalRedPacketConfig TryLoadCachedConfig()
        {
            try
            {
                string path = GetCachePath();
                if (!File.Exists(path))
                {
                    return null;
                }
                string raw = File.ReadAllText(path, Encoding.UTF8);
                FestivalRedPacketConfig parsed;
                if (TryBuildConfig(raw, out parsed))
                {
                    return parsed;
                }
                WarnOnce("本地配置缓存校验失败，使用内置默认配置。");
            }
            catch (Exception ex)
            {
                WarnOnce("读取本地配置缓存失败: " + ex.Message);
            }
            return null;
        }

        private static void SaveCache(string raw)
        {
            try
            {
                string folder = GenFilePaths.ConfigFolderPath;
                if (!Directory.Exists(folder))
                {
                    Directory.CreateDirectory(folder);
                }
                File.WriteAllText(GetCachePath(), raw, new UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                WarnOnce("写入本地配置缓存失败: " + ex.Message);
            }
        }

        private static bool TrySendRedPacket(
            FestivalRedPacketEventConfig eventConfig,
            string today,
            List<object> components,
            GameComponent_FestivalRedPacket self,
            string modName,
            out string sendSummary)
        {
            sendSummary = "";
            if (eventConfig.letterOnly)
            {
                string letterTitle;
                string letterBody;
                string unusedDropLine;
                GetEventText(eventConfig, out letterTitle, out letterBody, out unusedDropLine);
                if (string.IsNullOrEmpty(letterTitle) || string.IsNullOrEmpty(letterBody))
                {
                    WarnOnce("事件 " + eventConfig.id + " 的标题或正文为空，跳过本次发放。");
                    return ReportPending(self, today, modName, "notext", "标题或正文为空");
                }
                try
                {
                    Find.LetterStack.ReceiveLetter(
                        letterTitle,
                        letterBody,
                        LetterDefOf.NeutralEvent,
                        (LookTargets)null);
                }
                catch (Exception ex)
                {
                    WarnOnce("发送节日提醒信件失败，稍后重试: " + ex.Message);
                    return ReportPending(self, today, modName, "letterex", "发送节日提醒信件失败");
                }
                FestivalRedPacketReflection.MarkAllComponents(components, today, modName);
                sendSummary = "仅发送普通提醒，无空投，已同步 " +
                    components.Count.ToString(CultureInfo.InvariantCulture) + " 个模组组件";
                return true;
            }

            RewardEntry reward = PickWeightedReward(eventConfig.rewards);
            if (reward == null || reward.def == null)
            {
                WarnOnce("事件 " + eventConfig.id + " 没有可用奖励物品，跳过本次发放。");
                return ReportPending(self, today, modName, "noreward", "没有可用奖励物品");
            }
            List<QuantityEntry> quantityOptions = ChooseQuantityOptions(eventConfig, reward);
            int amount = PickWeightedQuantity(quantityOptions);
            if (amount <= 0)
            {
                WarnOnce("数量权重配置没有有效条目，跳过本次发放。");
                return ReportPending(self, today, modName, "noamount", "数量权重没有有效条目");
            }

            string title;
            string body;
            string dropLine;
            GetEventText(eventConfig, out title, out body, out dropLine);
            if (string.IsNullOrEmpty(title) || string.IsNullOrEmpty(body))
            {
                WarnOnce("事件 " + eventConfig.id + " 的标题或正文为空，跳过本次发放。");
                return ReportPending(self, today, modName, "notext", "标题或正文为空");
            }

            bool english = IsEnglishActive();
            List<string> itemTexts = new List<string>();
            itemTexts.Add(reward.def.LabelCap + " ×" +
                amount.ToString(CultureInfo.InvariantCulture));
            float referenceValue = Mathf.Max(0f, reward.def.BaseMarketValue * amount);

            List<string> extraDefNames = new List<string>();
            List<int> extraCounts = new List<int>();
            if (eventConfig.grantAllBonus && eventConfig.bonusRewards != null && eventConfig.bonusRewards.Count > 0)
            {
                for (int i = 0; i < eventConfig.bonusRewards.Count; i++)
                {
                    RewardEntry bonus = eventConfig.bonusRewards[i];
                    if (bonus == null || bonus.def == null ||
                        string.Equals(bonus.thingDef, reward.thingDef, StringComparison.Ordinal))
                    {
                        continue;
                    }
                    int bonusAmount = PickWeightedQuantity(ChooseQuantityOptions(eventConfig, bonus));
                    if (bonusAmount <= 0)
                    {
                        continue;
                    }
                    extraDefNames.Add(bonus.thingDef);
                    extraCounts.Add(bonusAmount);
                    itemTexts.Add(bonus.def.LabelCap + " ×" +
                        bonusAmount.ToString(CultureInfo.InvariantCulture));
                    referenceValue += Mathf.Max(0f, bonus.def.BaseMarketValue * bonusAmount);
                }
            }

            string itemText = string.Join(english ? ", " : "、", itemTexts.ToArray());
            string valueText = referenceValue.ToString("0.##", CultureInfo.InvariantCulture);
            string referenceLine = english
                ? "Estimated value: about " + valueText + " silver."
                : "参考价值：约" + valueText + "白银。";
            string tipLine = english
                ? "The drop will only be launched after you accept. If you reject, nothing will be given this time."
                : "接受后才会空投到殖民地附近，拒绝则本次不发放。";
            string fullBody = body + "\n\n" + dropLine.Replace("{0}", itemText) +
                "\n\n" + referenceLine + "\n" + tipLine;

            LetterDef choiceDef = EnsureChoiceLetterDef();
            if (choiceDef == null)
            {
                WarnOnce("选择信件定义不可用，跳过本次发放。");
                return ReportPending(self, today, modName, "nodef", "选择信件定义不可用");
            }

            ChoiceLetter choiceLetter;
            try
            {
                choiceLetter = LetterMaker.MakeLetter(title, fullBody, choiceDef);
            }
            catch (Exception ex)
            {
                WarnOnce("创建选择信件失败，稍后重试: " + ex.Message);
                return ReportPending(self, today, modName, "letterex", "创建选择信件失败");
            }
            ChoiceLetter_FestivalRedPacket letter = choiceLetter as ChoiceLetter_FestivalRedPacket;
            if (letter == null)
            {
                WarnOnce("创建选择信件失败：信件类型不匹配。");
                return ReportPending(self, today, modName, "lettertype", "选择信件类型不匹配");
            }
            letter.title = title;
            letter.eventId = eventConfig.id;
            letter.thingDefName = reward.thingDef;
            letter.amount = amount;
            letter.referenceValue = referenceValue;
            letter.senderMod = modName;
            letter.eventDate = today;
            letter.extraThingDefNames = extraDefNames;
            letter.extraAmounts = extraCounts;

            try
            {
                Find.LetterStack.ReceiveLetter(letter);
            }
            catch (Exception ex)
            {
                WarnOnce("发送选择信件失败，稍后重试: " + ex.Message);
                return ReportPending(self, today, modName, "letterex", "发送选择信件失败");
            }

            FestivalRedPacketReflection.MarkAllComponents(components, today, modName);
            sendSummary = "已发送选择信：" + itemText + "，参考价值约" + valueText +
                "白银，已同步 " +
                components.Count.ToString(CultureInfo.InvariantCulture) + " 个模组组件";
            return true;
        }

        private static string BuildChoiceLetterDefName()
        {
            string assemblyName = "Unknown";
            try
            {
                assemblyName = typeof(ChoiceLetter_FestivalRedPacket).Assembly.GetName().Name ?? "Unknown";
            }
            catch
            {
            }
            StringBuilder builder = new StringBuilder(ChoiceLetterDefNamePrefix);
            for (int i = 0; i < assemblyName.Length; i++)
            {
                char c = assemblyName[i];
                builder.Append(char.IsLetterOrDigit(c) ? c : '_');
            }
            return builder.ToString();
        }

        public static void EnsureChoiceLetterDefRegistered()
        {
            try
            {
                LetterDef existing = DefDatabase<LetterDef>.GetNamedSilentFail(ChoiceLetterDefName);
                if (existing != null)
                {
                    if (existing.letterClass != typeof(ChoiceLetter_FestivalRedPacket))
                    {
                        existing.letterClass = typeof(ChoiceLetter_FestivalRedPacket);
                    }
                    if (existing.arriveSound == null)
                    {
                        existing.arriveSound = SoundDefOf.LetterArrive;
                    }
                    return;
                }

                LetterDef def = new LetterDef();
                def.defName = ChoiceLetterDefName;
                def.label = "节日红包";
                def.letterClass = typeof(ChoiceLetter_FestivalRedPacket);
                def.arriveSound = SoundDefOf.LetterArrive;
                def.ResolveDefNameHash();
                DefDatabase<LetterDef>.Add(def);
            }
            catch (Exception ex)
            {
                WarnOnce("注册选择信件定义失败: " + ex.Message);
            }
        }

        private static LetterDef EnsureChoiceLetterDef()
        {
            EnsureChoiceLetterDefRegistered();
            try
            {
                return DefDatabase<LetterDef>.GetNamedSilentFail(ChoiceLetterDefName);
            }
            catch
            {
                return null;
            }
        }

        public static string GetChoiceLetterAcceptBlockReason(ChoiceLetter_FestivalRedPacket letter)
        {
            if (letter == null)
            {
                return "";
            }
            if (FindPrimaryColonyMap() == null)
            {
                return IsEnglishActive()
                    ? "No player colony map is available right now."
                    : "当前没有可用的玩家殖民地地图，暂时无法接受空投。";
            }
            if (FindThingDef(letter.thingDefName) == null)
            {
                return IsEnglishActive()
                    ? "The reward item is not available in this game."
                    : "奖励物品在当前游戏中不存在，无法接受空投。";
            }
            if (letter.amount <= 0)
            {
                return IsEnglishActive()
                    ? "The reward amount is invalid."
                    : "奖励数量无效，无法接受空投。";
            }
            return "";
        }

        public static bool TryAcceptChoiceLetter(ChoiceLetter_FestivalRedPacket letter)
        {
            if (letter == null)
            {
                return false;
            }
            ThingDef def = FindThingDef(letter.thingDefName);
            if (def == null)
            {
                ShowChoiceMessage(
                    "奖励物品在当前游戏中不存在，无法接受空投。",
                    "The reward item is not available in this game.");
                return false;
            }
            if (letter.amount <= 0)
            {
                ShowChoiceMessage(
                    "奖励数量无效，无法接受空投。",
                    "The reward amount is invalid.");
                return false;
            }
            Map map = FindPrimaryColonyMap();
            if (map == null)
            {
                ShowChoiceMessage(
                    "当前没有可用的玩家殖民地地图，暂时无法接受空投。",
                    "No player colony map is available right now.");
                return false;
            }

            IntVec3 dropCell;
            bool foundDropCell;
            try
            {
                foundDropCell = DropCellFinder.TryFindDropSpotNear(
                    map.Center,
                    map,
                    out dropCell,
                    allowFogged: false,
                    canRoofPunch: false,
                    allowIndoors: false,
                    size: null,
                    mustBeReachableFromCenter: true);
            }
            catch (Exception ex)
            {
                WarnOnce("查找空投落点时出现异常: " + ex.Message);
                ShowChoiceMessage(
                    "查找空投落点时出现异常，请稍后再试。",
                    "Something went wrong while looking for a drop spot. Please try again.");
                return false;
            }
            if (!foundDropCell)
            {
                ShowChoiceMessage(
                    "主殖民地暂时找不到有效室外空投落点，请稍后再试。",
                    "No valid outdoor drop spot was found near the colony. Please try again.");
                return false;
            }

            List<Thing> dropThings = new List<Thing>();
            int totalDropped = AppendDropStacks(dropThings, def, letter.amount);
            if (letter.extraThingDefNames != null && letter.extraAmounts != null)
            {
                int extraCount = Mathf.Min(letter.extraThingDefNames.Count, letter.extraAmounts.Count);
                for (int i = 0; i < extraCount; i++)
                {
                    ThingDef extraDef = FindThingDef(letter.extraThingDefNames[i]);
                    int extraAmt = letter.extraAmounts[i];
                    if (extraDef != null && extraAmt > 0)
                    {
                        totalDropped += AppendDropStacks(dropThings, extraDef, extraAmt);
                    }
                }
            }
            if (dropThings.Count == 0 || totalDropped <= 0)
            {
                ShowChoiceMessage(
                    "生成空投物品失败，请稍后再试。",
                    "Failed to create the drop items. Please try again.");
                return false;
            }

            try
            {
                DropPodUtility.DropThingsNear(
                    dropCell,
                    map,
                    dropThings,
                    110,
                    false,
                    false,
                    false,
                    true,
                    false,
                    Faction.OfPlayer);
            }
            catch (Exception ex)
            {
                WarnOnce("接受选择信时空投失败: " + ex.Message);
                ShowChoiceMessage(
                    "投放空投失败，请稍后再试。",
                    "Failed to launch the drop. Please try again.");
                return false;
            }

            Log.Message(LogPrefix + "已接受选择信：" + letter.eventDate + "，" +
                letter.eventId + "，" + def.defName + " ×" +
                totalDropped.ToString(CultureInfo.InvariantCulture) + "，落点 (" +
                dropCell.x.ToString(CultureInfo.InvariantCulture) + ", " +
                dropCell.y.ToString(CultureInfo.InvariantCulture) + ", " +
                dropCell.z.ToString(CultureInfo.InvariantCulture) + ")");
            return true;
        }

        public static void RejectChoiceLetter(ChoiceLetter_FestivalRedPacket letter)
        {
            if (letter == null)
            {
                return;
            }
            Log.Message(LogPrefix + "已拒绝选择信：" + letter.eventDate + "，" +
                letter.eventId + "，" + letter.thingDefName + " ×" +
                letter.amount.ToString(CultureInfo.InvariantCulture) + "，本次不发放");
        }

        private static void ShowChoiceMessage(string zh, string en)
        {
            Messages.Message(IsEnglishActive() ? en : zh, MessageTypeDefOf.RejectInput, false);
        }

        private static List<QuantityEntry> ChooseQuantityOptions(
            FestivalRedPacketEventConfig eventConfig,
            RewardEntry reward)
        {
            if (reward != null && reward.quantityOptions != null && reward.quantityOptions.Count > 0)
            {
                return reward.quantityOptions;
            }
            if (eventConfig != null && eventConfig.quantityOptions != null && eventConfig.quantityOptions.Count > 0)
            {
                return eventConfig.quantityOptions;
            }
            if (activeConfig != null && activeConfig.quantityOptions != null && activeConfig.quantityOptions.Count > 0)
            {
                return activeConfig.quantityOptions;
            }
            return BuildDefaultQuantityOptions();
        }

        private static Map FindPrimaryColonyMap()
        {
            try
            {
                Map fallbackHome = null;
                if (Find.Maps != null)
                {
                    for (int i = 0; i < Find.Maps.Count; i++)
                    {
                        Map map = Find.Maps[i];
                        if (map == null || !map.IsPlayerHome)
                        {
                            continue;
                        }
                        MapParent parent = map.Parent;
                        if (parent == null || parent.Faction != Faction.OfPlayer)
                        {
                            continue;
                        }
                        if (parent.def != null && !parent.def.canBePlayerHome)
                        {
                            continue;
                        }
                        if (parent is Settlement)
                        {
                            return map;
                        }
                        if (fallbackHome == null)
                        {
                            fallbackHome = map;
                        }
                    }
                }
                if (fallbackHome != null)
                {
                    return fallbackHome;
                }
                Map anyHome = Find.AnyPlayerHomeMap;
                if (anyHome != null && anyHome.IsPlayerHome &&
                    (anyHome.Parent == null || anyHome.Parent.Faction == Faction.OfPlayer))
                {
                    return anyHome;
                }
            }
            catch (Exception ex)
            {
                WarnOnce("查找玩家主殖民地地图失败: " + ex.Message);
            }
            return null;
        }

        private static int AppendDropStacks(List<Thing> dropThings, ThingDef def, int amount)
        {
            if (dropThings == null || def == null || amount <= 0)
            {
                return 0;
            }
            int added = 0;
            int stackLimit = Mathf.Max(1, def.stackLimit);
            int remaining = amount;
            while (remaining > 0)
            {
                int count = Mathf.Min(remaining, stackLimit);
                Thing thing = ThingMaker.MakeThing(def, null);
                if (thing == null)
                {
                    break;
                }
                thing.stackCount = count;
                dropThings.Add(thing);
                added += count;
                remaining -= count;
            }
            return added;
        }

        private static RewardEntry PickWeightedReward(List<RewardEntry> rewards)
        {
            RewardEntry picked = PickWeightedRewardRaw(rewards, false);
            if (picked == null)
            {
                return null;
            }
            if (picked.def != null)
            {
                return picked;
            }
            RewardEntry fallback = PickFallbackCurrencyReward(rewards);
            if (fallback != null)
            {
                return fallback;
            }
            return PickWeightedRewardRaw(rewards, true);
        }

        private static RewardEntry PickWeightedRewardRaw(List<RewardEntry> rewards, bool requireLoadedDef)
        {
            if (rewards == null || rewards.Count == 0)
            {
                return null;
            }
            float totalWeight = 0f;
            for (int i = 0; i < rewards.Count; i++)
            {
                RewardEntry entry = rewards[i];
                if (entry != null && entry.weight > 0f &&
                    (entry.def != null || (!requireLoadedDef && entry.optional)))
                {
                    totalWeight += entry.weight;
                }
            }
            if (totalWeight <= 0f)
            {
                return null;
            }
            float roll = Rand.Value * totalWeight;
            for (int i = 0; i < rewards.Count; i++)
            {
                RewardEntry entry = rewards[i];
                if (entry == null || entry.weight <= 0f ||
                    (entry.def == null && (requireLoadedDef || !entry.optional)))
                {
                    continue;
                }
                if (roll < entry.weight)
                {
                    return entry;
                }
                roll -= entry.weight;
            }
            for (int i = rewards.Count - 1; i >= 0; i--)
            {
                RewardEntry entry = rewards[i];
                if (entry != null && entry.weight > 0f &&
                    (entry.def != null || (!requireLoadedDef && entry.optional)))
                {
                    return entry;
                }
            }
            return null;
        }

        private static RewardEntry PickFallbackCurrencyReward(List<RewardEntry> rewards)
        {
            if (rewards == null || rewards.Count == 0)
            {
                return null;
            }
            List<RewardEntry> fallbackPool = new List<RewardEntry>();
            for (int i = 0; i < rewards.Count; i++)
            {
                RewardEntry entry = rewards[i];
                if (entry != null && entry.def != null && entry.weight > 0f &&
                    (string.Equals(entry.thingDef, "Silver", StringComparison.Ordinal) ||
                     string.Equals(entry.thingDef, "Gold", StringComparison.Ordinal)))
                {
                    fallbackPool.Add(entry);
                }
            }
            return PickWeightedRewardRaw(fallbackPool, true);
        }

        private static int PickWeightedQuantity(List<QuantityEntry> options)
        {
            if (options == null || options.Count == 0)
            {
                return 0;
            }
            float totalWeight = 0f;
            for (int i = 0; i < options.Count; i++)
            {
                if (options[i] != null && options[i].amount > 0 && options[i].weight > 0f)
                {
                    totalWeight += options[i].weight;
                }
            }
            if (totalWeight <= 0f)
            {
                return 0;
            }
            float roll = Rand.Value * totalWeight;
            for (int i = 0; i < options.Count; i++)
            {
                QuantityEntry entry = options[i];
                if (entry == null || entry.amount <= 0 || entry.weight <= 0f)
                {
                    continue;
                }
                if (roll < entry.weight)
                {
                    return entry.amount;
                }
                roll -= entry.weight;
            }
            for (int i = options.Count - 1; i >= 0; i--)
            {
                if (options[i] != null && options[i].amount > 0 && options[i].weight > 0f)
                {
                    return options[i].amount;
                }
            }
            return 0;
        }

        private static void GetEventText(FestivalRedPacketEventConfig ev, out string title, out string body, out string dropLine)
        {
            bool english = IsEnglishActive();
            title = english && !string.IsNullOrEmpty(ev.title_en) ? ev.title_en : ev.title_zh;
            body = english && !string.IsNullOrEmpty(ev.body_en) ? ev.body_en : ev.body_zh;
            dropLine = english && !string.IsNullOrEmpty(ev.dropLine_en) ? ev.dropLine_en : ev.dropLine_zh;
            if (string.IsNullOrEmpty(dropLine))
            {
                dropLine = "本次空投：{0}";
            }
        }

        public static bool IsEnglishActive()
        {
            try
            {
                var active = LanguageDatabase.activeLanguage;
                if (active == null || string.IsNullOrEmpty(active.folderName))
                {
                    return false;
                }
                return active.folderName.IndexOf("English", StringComparison.OrdinalIgnoreCase) >= 0;
            }
            catch
            {
                return false;
            }
        }

        private static string SafeTranslate(string key, string fallback)
        {
            try
            {
                string value = key.Translate();
                if (!string.IsNullOrEmpty(value) && value != key)
                {
                    return value;
                }
            }
            catch
            {
            }
            return fallback;
        }

        private static FestivalRedPacketConfig BuildDefaultConfig()
        {
            FestivalRedPacketConfig config = new FestivalRedPacketConfig();
            config.version = 1;
            config.quantityOptions = BuildDefaultQuantityOptions();
            config.rewards = BuildDefaultRewards();
            config.bonusRewards = BuildDefaultBonusRewards();
            config.events = BuildDefaultEvents();
            return config;
        }

        private static List<QuantityEntry> BuildDefaultQuantityOptions()
        {
            return BuildTierQuantityOptions(66, 88, 99);
        }

        private static List<QuantityEntry> BuildTierQuantityOptions(int low, int middle, int high)
        {
            List<QuantityEntry> options = new List<QuantityEntry>();
            options.Add(new QuantityEntry { amount = low, weight = 80f });
            options.Add(new QuantityEntry { amount = middle, weight = 18f });
            options.Add(new QuantityEntry { amount = high, weight = 2f });
            return options;
        }

        private static List<QuantityEntry> BuildBigQuantityOptions()
        {
            List<QuantityEntry> options = new List<QuantityEntry>();
            options.Add(new QuantityEntry { amount = 666, weight = 60f });
            options.Add(new QuantityEntry { amount = 888, weight = 30f });
            options.Add(new QuantityEntry { amount = 2027, weight = 10f });
            return options;
        }

        private static List<QuantityEntry> BuildFixedQuantityOptions(int amount)
        {
            List<QuantityEntry> options = new List<QuantityEntry>();
            options.Add(new QuantityEntry { amount = amount, weight = 100f });
            return options;
        }

        private static List<QuantityEntry> CloneQuantityOptions(List<QuantityEntry> source)
        {
            List<QuantityEntry> copy = new List<QuantityEntry>();
            if (source != null)
            {
                for (int i = 0; i < source.Count; i++)
                {
                    QuantityEntry entry = source[i];
                    if (entry != null)
                    {
                        copy.Add(new QuantityEntry { amount = entry.amount, weight = entry.weight });
                    }
                }
            }
            return copy;
        }

        private static List<FestivalRedPacketEventConfig> BuildDefaultEvents()
        {
            List<FestivalRedPacketEventConfig> events = new List<FestivalRedPacketEventConfig>();
            FestivalRedPacketEventConfig newYear = new FestivalRedPacketEventConfig();
            newYear.id = "newyear_2027";
            newYear.dates = new List<string>(new string[] { "2027-01-01" });
            newYear.title_zh = SafeTranslate("Maiya_FestivalRedPacket_NewYear_Title", "元旦红包到了");
            newYear.body_zh = SafeTranslate(
                "Maiya_FestivalRedPacket_NewYear_Body",
                "2027年到了，麦丫大叔祝大家2027新年快乐。\n\n" +
                "过去一年辛苦了。新的一年里，愿你的殖民地不缺粮、不缺电，屋子暖和，小人平安，出门遇上的都是好事。今天先把活计放一放，吃顿热饭，和身边的人说声新年好。\n\n" +
                "红包已经准备好了，接受后会空投到殖民地附近。");
            newYear.dropLine_zh = SafeTranslate("Maiya_FestivalRedPacket_DropLine", "本次空投：{0}");
            newYear.title_en = "";
            newYear.body_en = "";
            newYear.dropLine_en = "";
            newYear.letterOnly = false;
            newYear.quantityOptions = BuildDefaultQuantityOptions();
            newYear.rewards = BuildNewYearRewards();
            events.Add(newYear);

            FestivalRedPacketEventConfig firstDay = new FestivalRedPacketEventConfig();
            firstDay.id = "spring_d01_2027";
            firstDay.dates = new List<string>(new string[] { "2027-02-06" });
            firstDay.title_zh = SafeTranslate("Maiya_FestivalRedPacket_Spring_Title", "新春红包到了");
            firstDay.body_zh = SafeTranslate(
                "Maiya_FestivalRedPacket_Spring_Body",
                "丁未羊年到了，麦丫大叔祝大家2027新年快乐，新春如意。\n\n" +
                "愿新的一年里，仓里有余粮，家里有灯火，路上少风雨，身边有可靠的人搭把手。走亲访友的事交给来客，先照顾好自家的小人，热热闹闹过个好年。\n\n" +
                "红包已经准备好了，接受后会空投到殖民地附近。");
            firstDay.dropLine_zh = SafeTranslate("Maiya_FestivalRedPacket_DropLine", "本次空投：{0}");
            firstDay.title_en = "";
            firstDay.body_en = "";
            firstDay.dropLine_en = "";
            firstDay.letterOnly = false;
            firstDay.grantAllBonus = true;
            firstDay.quantityOptions = BuildDefaultQuantityOptions();
            firstDay.rewards = BuildFirstDayRewards();
            firstDay.bonusRewards = BuildDefaultBonusRewards();
            events.Add(firstDay);

            FestivalRedPacketEventConfig spring = new FestivalRedPacketEventConfig();
            spring.id = "spring_2027";
            spring.dates = new List<string>(new string[]
            {
                "2027-02-07", "2027-02-08", "2027-02-09",
                "2027-02-10", "2027-02-11", "2027-02-12"
            });
            spring.title_zh = SafeTranslate("Maiya_FestivalRedPacket_Spring_Title", "新春红包到了");
            spring.body_zh = SafeTranslate(
                "Maiya_FestivalRedPacket_Spring_Body",
                "丁未羊年到了，麦丫大叔祝大家2027新年快乐，新春如意。\n\n" +
                "愿新的一年里，仓里有余粮，家里有灯火，路上少风雨，身边有可靠的人搭把手。走亲访友的事交给来客，先照顾好自家的小人，热热闹闹过个好年。\n\n" +
                "新春红包已经准备好了，接受后会空投到殖民地附近。");
            spring.dropLine_zh = SafeTranslate("Maiya_FestivalRedPacket_DropLine", "本次空投：{0}");
            spring.title_en = "";
            spring.body_en = "";
            spring.dropLine_en = "";
            spring.letterOnly = false;
            spring.quantityOptions = BuildDefaultQuantityOptions();
            spring.rewards = BuildDefaultRewards();
            events.Add(spring);
            return events;
        }

        private static List<RewardEntry> BuildDefaultRewards()
        {
            return BuildRewardsWithSilverQuantities(BuildTierQuantityOptions(666, 888, 999));
        }

        private static List<RewardEntry> BuildNewYearRewards()
        {
            return BuildRewardsWithSilverQuantities(BuildBigQuantityOptions());
        }

        private static List<RewardEntry> BuildFirstDayRewards()
        {
            return BuildRewardsWithSilverQuantities(BuildFixedQuantityOptions(2027));
        }

        private static List<RewardEntry> BuildRewardsWithSilverQuantities(List<QuantityEntry> silverOptions)
        {
            List<RewardEntry> rewards = new List<RewardEntry>();
            rewards.Add(MakeReward("Silver", 48f, CloneQuantityOptions(silverOptions), false));
            rewards.Add(MakeReward("Gold", 48f, BuildTierQuantityOptions(66, 88, 99), false));
            rewards.Add(MakeReward("RimTalk_RainbowCandy", 1f, BuildFixedQuantityOptions(1), true));
            rewards.Add(MakeReward("RAV_MaLiangStylus", 1f, BuildFixedQuantityOptions(1), true));
            rewards.Add(MakeReward("CrystalMaterial", 1f, BuildFixedQuantityOptions(8), true));
            rewards.Add(MakeReward("TITAN_RawTitanTuber", 1f, BuildFixedQuantityOptions(6), true));
            return rewards;
        }

        private static List<RewardEntry> BuildDefaultBonusRewards()
        {
            List<RewardEntry> bonuses = new List<RewardEntry>();
            bonuses.Add(MakeReward("RimTalk_RainbowCandy", 1f, BuildFixedQuantityOptions(1), true));
            bonuses.Add(MakeReward("RAV_MaLiangStylus", 1f, BuildFixedQuantityOptions(1), true));
            bonuses.Add(MakeReward("CrystalMaterial", 1f, BuildFixedQuantityOptions(8), true));
            bonuses.Add(MakeReward("TITAN_RawTitanTuber", 1f, BuildFixedQuantityOptions(6), true));
            return bonuses;
        }

        private static RewardEntry MakeReward(
            string defName,
            float weight,
            List<QuantityEntry> quantityOptions,
            bool optional = false)
        {
            RewardEntry entry = new RewardEntry();
            entry.thingDef = defName;
            entry.weight = weight;
            entry.def = FindThingDef(defName);
            entry.optional = optional;
            entry.quantityOptions = CloneQuantityOptions(quantityOptions);
            return entry;
        }

        private static List<RewardEntry> CloneRewards(List<RewardEntry> source)
        {
            List<RewardEntry> copy = new List<RewardEntry>();
            if (source != null)
            {
                for (int i = 0; i < source.Count; i++)
                {
                    RewardEntry entry = source[i];
                    if (entry == null)
                    {
                        continue;
                    }
                    copy.Add(new RewardEntry
                    {
                        thingDef = entry.thingDef,
                        weight = entry.weight,
                        def = entry.def,
                        optional = entry.optional,
                        quantityOptions = CloneQuantityOptions(entry.quantityOptions)
                    });
                }
            }
            return copy;
        }

        private static FestivalRedPacketEventConfig FindDefaultEvent(string id)
        {
            List<FestivalRedPacketEventConfig> defaults = BuildDefaultEvents();
            for (int i = 0; i < defaults.Count; i++)
            {
                if (string.Equals(defaults[i].id, id, StringComparison.Ordinal))
                {
                    return defaults[i];
                }
            }
            return null;
        }

        private static ThingDef FindThingDef(string defName)
        {
            if (string.IsNullOrEmpty(defName))
            {
                return null;
            }
            try
            {
                return DefDatabase<ThingDef>.GetNamedSilentFail(defName);
            }
            catch
            {
                return null;
            }
        }

        private static bool TryBuildConfig(string raw, out FestivalRedPacketConfig result)
        {
            result = null;
            if (string.IsNullOrEmpty(raw))
            {
                WarnOnce("配置内容为空");
                return false;
            }
            object parsed;
            try
            {
                parsed = MiniJson.Parse(raw);
            }
            catch (Exception ex)
            {
                WarnOnce("配置JSON解析失败: " + ex.Message);
                return false;
            }
            Dictionary<string, object> root = parsed as Dictionary<string, object>;
            if (root == null)
            {
                WarnOnce("配置根节点不是JSON对象");
                return false;
            }
            CheckUnknownFields(root, TopLevelFields, "配置");

            object versionValue;
            double versionNumber;
            if (!root.TryGetValue("version", out versionValue) ||
                !TryReadNumber(versionValue, out versionNumber) ||
                Math.Abs(versionNumber - 1.0) > 0.0001)
            {
                WarnOnce("version 缺失或不是 1，整份配置改用内置默认配置");
                return false;
            }

            FestivalRedPacketConfig config = new FestivalRedPacketConfig();
            config.version = 1;

            object quantityValue;
            List<QuantityEntry> quantities = new List<QuantityEntry>();
            if (root.TryGetValue("quantityOptions", out quantityValue))
            {
                quantities = ParseQuantityOptions(quantityValue);
                if (quantities.Count == 0)
                {
                    WarnOnce("quantityOptions 没有有效条目，使用默认数量权重 66/88/99 = 80/18/2");
                    quantities = BuildDefaultQuantityOptions();
                }
            }
            else
            {
                WarnOnce("quantityOptions 缺失，使用默认数量权重 66/88/99 = 80/18/2");
                quantities = BuildDefaultQuantityOptions();
            }
            config.quantityOptions = quantities;

            object defaultRewardsValue;
            List<RewardEntry> defaultRewards = new List<RewardEntry>();
            if (root.TryGetValue("rewards", out defaultRewardsValue))
            {
                defaultRewards = ParseRewards(defaultRewardsValue, "配置", false);
                if (defaultRewards.Count == 0)
                {
                    WarnOnce("rewards 没有有效条目，使用默认奖励物品");
                    defaultRewards = BuildDefaultRewards();
                }
            }
            else
            {
                WarnOnce("rewards 缺失，使用默认奖励物品");
                defaultRewards = BuildDefaultRewards();
            }
            config.rewards = defaultRewards;

            object defaultBonusRewardsValue;
            List<RewardEntry> defaultBonusRewards = new List<RewardEntry>();
            if (root.TryGetValue("bonusRewards", out defaultBonusRewardsValue))
            {
                defaultBonusRewards = ParseRewards(defaultBonusRewardsValue, "配置", true);
            }
            else
            {
                defaultBonusRewards = BuildDefaultBonusRewards();
            }
            config.bonusRewards = defaultBonusRewards;

            object eventsValue;
            List<FestivalRedPacketEventConfig> events = new List<FestivalRedPacketEventConfig>();
            if (root.TryGetValue("events", out eventsValue))
            {
                events = ParseEvents(eventsValue, quantities, defaultRewards, defaultBonusRewards);
                if (events.Count == 0)
                {
                    WarnOnce("events 没有有效条目，使用默认节日事件");
                    events = BuildDefaultEvents();
                }
            }
            else
            {
                WarnOnce("events 缺失，使用默认节日事件");
                events = BuildDefaultEvents();
            }
            config.events = events;

            result = config;
            return true;
        }

        private static List<QuantityEntry> ParseQuantityOptions(object value)
        {
            List<QuantityEntry> result = new List<QuantityEntry>();
            List<object> array = value as List<object>;
            if (array == null)
            {
                WarnOnce("quantityOptions 必须是数组");
                return result;
            }
            for (int i = 0; i < array.Count; i++)
            {
                Dictionary<string, object> item = array[i] as Dictionary<string, object>;
                if (item == null)
                {
                    WarnOnce("quantityOptions 中的条目不是对象，已跳过");
                    continue;
                }
                CheckUnknownFields(item, QuantityFields, "quantityOptions[]");
                object amountValue;
                object weightValue;
                int amount = 0;
                float weight = 0f;
                bool amountOk = item.TryGetValue("amount", out amountValue) && TryReadPositiveInt(amountValue, out amount);
                bool weightOk = item.TryGetValue("weight", out weightValue) && TryReadPositiveFloat(weightValue, out weight);
                if (!amountOk || !weightOk)
                {
                    WarnOnce("quantityOptions 条目的 amount 或 weight 无效，已跳过");
                    continue;
                }
                QuantityEntry entry = new QuantityEntry();
                entry.amount = amount;
                entry.weight = weight;
                result.Add(entry);
            }
            return result;
        }

        private static List<FestivalRedPacketEventConfig> ParseEvents(
            object value,
            List<QuantityEntry> defaultQuantities,
            List<RewardEntry> defaultRewards,
            List<RewardEntry> defaultBonusRewards)
        {
            List<FestivalRedPacketEventConfig> result = new List<FestivalRedPacketEventConfig>();
            List<object> array = value as List<object>;
            if (array == null)
            {
                WarnOnce("events 必须是数组");
                return result;
            }
            for (int i = 0; i < array.Count; i++)
            {
                Dictionary<string, object> item = array[i] as Dictionary<string, object>;
                if (item == null)
                {
                    WarnOnce("events 中的条目不是对象，已跳过");
                    continue;
                }
                CheckUnknownFields(item, EventFields, "events[]");

                string id;
                if (!TryGetNonEmptyString(item, "id", out id))
                {
                    WarnOnce("events 中的条目缺少有效 id，已跳过");
                    continue;
                }
                FestivalRedPacketEventConfig fallback = FindDefaultEvent(id);
                FestivalRedPacketEventConfig eventConfig = new FestivalRedPacketEventConfig();
                eventConfig.id = id;

                object datesValue;
                List<string> dates = new List<string>();
                if (item.TryGetValue("dates", out datesValue))
                {
                    dates = ParseDates(datesValue);
                    if (dates.Count == 0)
                    {
                        if (fallback != null)
                        {
                            WarnOnce("事件 " + id + " 的 dates 没有有效日期，使用该事件默认日期");
                            dates = new List<string>(fallback.dates);
                        }
                    }
                }
                else if (fallback != null)
                {
                    WarnOnce("事件 " + id + " 缺少 dates，使用该事件默认日期");
                    dates = new List<string>(fallback.dates);
                }
                if (dates.Count == 0)
                {
                    WarnOnce("事件 " + id + " 没有有效日期，已跳过");
                    continue;
                }
                eventConfig.dates = dates;

                object letterOnlyValue;
                if (item.TryGetValue("letterOnly", out letterOnlyValue))
                {
                    if (letterOnlyValue is bool)
                    {
                        eventConfig.letterOnly = (bool)letterOnlyValue;
                    }
                    else
                    {
                        WarnOnce("事件 " + id + " 的 letterOnly 不是布尔值，按 false 处理");
                    }
                }

                if (!ReadRequiredText(item, "title_zh", id, fallback != null ? fallback.title_zh : null, out eventConfig.title_zh))
                {
                    continue;
                }
                if (!ReadRequiredText(item, "body_zh", id, fallback != null ? fallback.body_zh : null, out eventConfig.body_zh))
                {
                    continue;
                }
                if (eventConfig.letterOnly)
                {
                    eventConfig.dropLine_zh = ReadOptionalText(item, "dropLine_zh", id);
                }
                else if (!ReadDropLineText(item, "dropLine_zh", id, fallback != null ? fallback.dropLine_zh : null, out eventConfig.dropLine_zh))
                {
                    continue;
                }

                eventConfig.title_en = ReadOptionalText(item, "title_en", id);
                eventConfig.body_en = ReadOptionalText(item, "body_en", id);
                eventConfig.dropLine_en = ReadOptionalText(item, "dropLine_en", id);

                object eventQuantityValue;
                List<QuantityEntry> eventQuantities = new List<QuantityEntry>();
                if (item.TryGetValue("quantityOptions", out eventQuantityValue))
                {
                    eventQuantities = ParseQuantityOptions(eventQuantityValue);
                    if (eventQuantities.Count == 0)
                    {
                        WarnOnce("事件 " + id + " 的 quantityOptions 没有有效条目，沿用默认数量池");
                        eventQuantities = CloneQuantityOptions(defaultQuantities);
                    }
                }
                else
                {
                    eventQuantities = CloneQuantityOptions(defaultQuantities);
                }
                eventConfig.quantityOptions = eventQuantities;

                object rewardsValue;
                List<RewardEntry> rewards = new List<RewardEntry>();
                if (item.TryGetValue("rewards", out rewardsValue))
                {
                    rewards = ParseRewards(rewardsValue, id, false);
                    if (rewards.Count == 0)
                    {
                        WarnOnce("事件 " + id + " 的 rewards 没有有效条目，使用默认奖励物品池");
                        rewards = CloneRewards(defaultRewards);
                    }
                }
                else
                {
                    rewards = CloneRewards(defaultRewards);
                }
                eventConfig.rewards = rewards;

                object grantAllBonusValue;
                if (item.TryGetValue("grantAllBonus", out grantAllBonusValue))
                {
                    if (grantAllBonusValue is bool)
                    {
                        eventConfig.grantAllBonus = (bool)grantAllBonusValue;
                    }
                    else
                    {
                        WarnOnce("事件 " + id + " 的 grantAllBonus 不是布尔值，按 false 处理");
                    }
                }

                object bonusRewardsValue;
                List<RewardEntry> bonusRewards = new List<RewardEntry>();
                if (item.TryGetValue("bonusRewards", out bonusRewardsValue))
                {
                    bonusRewards = ParseRewards(bonusRewardsValue, id, true);
                }
                else
                {
                    bonusRewards = CloneRewards(defaultBonusRewards);
                }
                eventConfig.bonusRewards = bonusRewards;

                result.Add(eventConfig);
            }
            return result;
        }

        private static bool ReadRequiredText(
            Dictionary<string, object> item,
            string key,
            string eventId,
            string fallback,
            out string value)
        {
            value = "";
            if (TryGetNonEmptyString(item, key, out value))
            {
                return true;
            }
            if (fallback != null)
            {
                WarnOnce("事件 " + eventId + " 的 " + key + " 缺失或无效，使用默认值");
                value = fallback;
                return true;
            }
            WarnOnce("事件 " + eventId + " 的 " + key + " 缺失或无效，已跳过事件");
            return false;
        }

        private static bool ReadDropLineText(
            Dictionary<string, object> item,
            string key,
            string eventId,
            string fallback,
            out string value)
        {
            value = "";
            if (TryGetNonEmptyString(item, key, out value))
            {
                return true;
            }
            WarnOnce("事件 " + eventId + " 的 " + key + " 缺失或无效，使用默认空投行");
            value = fallback ?? "本次空投：{0}";
            return true;
        }

        private static string ReadOptionalText(Dictionary<string, object> item, string key, string eventId)
        {
            object value;
            if (!item.TryGetValue(key, out value))
            {
                return "";
            }
            string text = value as string;
            if (text == null)
            {
                WarnOnce("事件 " + eventId + " 的 " + key + " 不是字符串，已忽略");
                return "";
            }
            return text;
        }

        private static List<string> ParseDates(object value)
        {
            List<string> result = new List<string>();
            List<object> array = value as List<object>;
            if (array == null)
            {
                WarnOnce("dates 必须是数组");
                return result;
            }
            for (int i = 0; i < array.Count; i++)
            {
                string date = array[i] as string;
                DateTime parsed;
                if (string.IsNullOrEmpty(date) ||
                    date.Length != 10 ||
                    !DateTime.TryParseExact(
                        date,
                        "yyyy-MM-dd",
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.None,
                        out parsed))
                {
                    WarnOnce("日期格式无效(需要 yyyy-MM-dd): " + (date ?? "null"));
                    continue;
                }
                result.Add(date);
            }
            return result;
        }

        private static List<RewardEntry> ParseRewards(object value, string eventId, bool isBonus)
        {
            List<RewardEntry> result = new List<RewardEntry>();
            List<object> array = value as List<object>;
            if (array == null)
            {
                WarnOnce("事件 " + eventId + " 的 rewards 必须是数组");
                return result;
            }
            for (int i = 0; i < array.Count; i++)
            {
                Dictionary<string, object> item = array[i] as Dictionary<string, object>;
                if (item == null)
                {
                    WarnOnce("rewards 中的条目不是对象，已跳过");
                    continue;
                }
                CheckUnknownFields(item, RewardFields, "rewards[]");
                string defName;
                float weight = 1f;
                if (!TryGetNonEmptyString(item, "thingDef", out defName))
                {
                    WarnOnce("rewards 条目缺少有效 thingDef，已跳过");
                    continue;
                }
                object weightValue;
                if (item.TryGetValue("weight", out weightValue))
                {
                    if (!TryReadPositiveFloat(weightValue, out weight))
                    {
                        WarnOnce("rewards 条目的 weight 无效，已跳过");
                        continue;
                    }
                }
                else if (!isBonus)
                {
                    WarnOnce("rewards 条目的 weight 无效，已跳过");
                    continue;
                }
                bool optional = false;
                object optionalValue;
                if (item.TryGetValue("optional", out optionalValue))
                {
                    if (optionalValue is bool)
                    {
                        optional = (bool)optionalValue;
                    }
                    else
                    {
                        WarnOnce("rewards 条目的 optional 不是布尔值，按 false 处理");
                    }
                }
                else if (isBonus)
                {
                    optional = true;
                }
                ThingDef def = FindThingDef(defName);
                if (def == null && !optional)
                {
                    WarnOnce("rewards 中的物品 defName 不存在，已跳过: " + defName);
                    continue;
                }
                List<QuantityEntry> rewardQuantities = new List<QuantityEntry>();
                object rewardQuantitiesValue;
                if (item.TryGetValue("quantityOptions", out rewardQuantitiesValue))
                {
                    rewardQuantities = ParseQuantityOptions(rewardQuantitiesValue);
                    if (rewardQuantities.Count == 0)
                    {
                        WarnOnce("rewards 条目 " + defName + " 的 quantityOptions 没有有效条目，回退到事件或顶层数量池");
                        rewardQuantities = new List<QuantityEntry>();
                    }
                }
                RewardEntry entry = new RewardEntry();
                entry.thingDef = defName;
                entry.def = def;
                entry.weight = weight;
                entry.optional = optional;
                entry.quantityOptions = rewardQuantities;
                result.Add(entry);
            }
            return result;
        }

        private static void CheckUnknownFields(
            Dictionary<string, object> item,
            HashSet<string> allowed,
            string context)
        {
            foreach (string key in item.Keys)
            {
                if (!allowed.Contains(key))
                {
                    string label = context == "配置" ? "配置" : (context + " ");
                    WarnOnce(label + "包含未知字段 " + key + "，已忽略");
                }
            }
        }

        private static bool TryGetNonEmptyString(Dictionary<string, object> item, string key, out string value)
        {
            value = "";
            object raw;
            if (!item.TryGetValue(key, out raw))
            {
                return false;
            }
            string text = raw as string;
            if (text == null || text.Trim().Length == 0)
            {
                return false;
            }
            value = text;
            return true;
        }

        private static bool TryReadNumber(object value, out double number)
        {
            number = 0.0;
            if (!(value is double))
            {
                return false;
            }
            double parsed = (double)value;
            if (double.IsNaN(parsed) || double.IsInfinity(parsed))
            {
                return false;
            }
            number = parsed;
            return true;
        }

        private static bool TryReadPositiveInt(object value, out int number)
        {
            number = 0;
            double parsed;
            if (!TryReadNumber(value, out parsed))
            {
                return false;
            }
            if (parsed <= 0.0 || parsed > 1000000.0 || Math.Abs(parsed - Math.Floor(parsed)) > 0.0000001)
            {
                return false;
            }
            number = (int)parsed;
            return true;
        }

        private static bool TryReadPositiveFloat(object value, out float number)
        {
            number = 0f;
            double parsed;
            if (!TryReadNumber(value, out parsed))
            {
                return false;
            }
            if (parsed <= 0.0 || parsed > 1000000000.0)
            {
                return false;
            }
            float converted = (float)parsed;
            if (float.IsNaN(converted) || float.IsInfinity(converted) || converted <= 0f)
            {
                return false;
            }
            number = converted;
            return true;
        }
    }

    internal sealed class QuantityEntry
    {
        public int amount;
        public float weight;
    }

    internal sealed class RewardEntry
    {
        public string thingDef = "";
        public float weight;
        public ThingDef def;
        public bool optional;
        public List<QuantityEntry> quantityOptions = new List<QuantityEntry>();
    }

    internal sealed class FestivalRedPacketEventConfig
    {
        public string id = "";
        public List<string> dates = new List<string>();
        public string title_zh = "";
        public string body_zh = "";
        public string dropLine_zh = "";
        public string title_en = "";
        public string body_en = "";
        public string dropLine_en = "";
        public bool letterOnly = false;
        public bool grantAllBonus = false;
        public List<QuantityEntry> quantityOptions = new List<QuantityEntry>();
        public List<RewardEntry> rewards = new List<RewardEntry>();
        public List<RewardEntry> bonusRewards = new List<RewardEntry>();
    }

    internal sealed class FestivalRedPacketConfig
    {
        public int version = 1;
        public List<QuantityEntry> quantityOptions = new List<QuantityEntry>();
        public List<RewardEntry> rewards = new List<RewardEntry>();
        public List<RewardEntry> bonusRewards = new List<RewardEntry>();
        public List<FestivalRedPacketEventConfig> events = new List<FestivalRedPacketEventConfig>();

        public FestivalRedPacketEventConfig FindEventForDate(string date)
        {
            if (string.IsNullOrEmpty(date))
            {
                return null;
            }
            for (int i = 0; i < events.Count; i++)
            {
                FestivalRedPacketEventConfig ev = events[i];
                if (ev == null || ev.dates == null)
                {
                    continue;
                }
                for (int j = 0; j < ev.dates.Count; j++)
                {
                    if (string.Equals(ev.dates[j], date, StringComparison.Ordinal))
                    {
                        return ev;
                    }
                }
            }
            return null;
        }
    }

    internal static class MiniJson
    {
        public static object Parse(string json)
        {
            if (json == null)
            {
                throw new FormatException("JSON 为空");
            }
            int index = 0;
            object value = ParseValue(json, ref index, 0);
            SkipWhitespace(json, ref index);
            if (index != json.Length)
            {
                throw new FormatException("JSON 末尾有多余内容，位置 " + index);
            }
            return value;
        }

        private static object ParseValue(string s, ref int index, int depth)
        {
            if (depth > 64)
            {
                throw new FormatException("JSON 嵌套层数过深");
            }
            SkipWhitespace(s, ref index);
            if (index >= s.Length)
            {
                throw new FormatException("JSON 意外结束");
            }
            char c = s[index];
            if (c == '{')
            {
                return ParseObject(s, ref index, depth);
            }
            if (c == '[')
            {
                return ParseArray(s, ref index, depth);
            }
            if (c == '"')
            {
                return ParseString(s, ref index);
            }
            if (c == 't')
            {
                ExpectLiteral(s, ref index, "true");
                return true;
            }
            if (c == 'f')
            {
                ExpectLiteral(s, ref index, "false");
                return false;
            }
            if (c == 'n')
            {
                ExpectLiteral(s, ref index, "null");
                return null;
            }
            if (c == '-' || (c >= '0' && c <= '9'))
            {
                return ParseNumber(s, ref index);
            }
            throw new FormatException("JSON 意外字符 '" + c + "'，位置 " + index);
        }

        private static Dictionary<string, object> ParseObject(string s, ref int index, int depth)
        {
            Dictionary<string, object> result = new Dictionary<string, object>(StringComparer.Ordinal);
            index++;
            SkipWhitespace(s, ref index);
            if (index < s.Length && s[index] == '}')
            {
                index++;
                return result;
            }
            while (true)
            {
                SkipWhitespace(s, ref index);
                if (index >= s.Length || s[index] != '"')
                {
                    throw new FormatException("JSON 对象缺少字符串键，位置 " + index);
                }
                string key = ParseString(s, ref index);
                SkipWhitespace(s, ref index);
                if (index >= s.Length || s[index] != ':')
                {
                    throw new FormatException("JSON 对象缺少冒号，位置 " + index);
                }
                index++;
                object value = ParseValue(s, ref index, depth + 1);
                result[key] = value;
                SkipWhitespace(s, ref index);
                if (index >= s.Length)
                {
                    throw new FormatException("JSON 对象未闭合");
                }
                if (s[index] == ',')
                {
                    index++;
                    continue;
                }
                if (s[index] == '}')
                {
                    index++;
                    break;
                }
                throw new FormatException("JSON 对象需要逗号或右花括号，位置 " + index);
            }
            return result;
        }

        private static List<object> ParseArray(string s, ref int index, int depth)
        {
            List<object> result = new List<object>();
            index++;
            SkipWhitespace(s, ref index);
            if (index < s.Length && s[index] == ']')
            {
                index++;
                return result;
            }
            while (true)
            {
                object value = ParseValue(s, ref index, depth + 1);
                result.Add(value);
                SkipWhitespace(s, ref index);
                if (index >= s.Length)
                {
                    throw new FormatException("JSON 数组未闭合");
                }
                if (s[index] == ',')
                {
                    index++;
                    continue;
                }
                if (s[index] == ']')
                {
                    index++;
                    break;
                }
                throw new FormatException("JSON 数组需要逗号或右方括号，位置 " + index);
            }
            return result;
        }

        private static string ParseString(string s, ref int index)
        {
            if (index >= s.Length || s[index] != '"')
            {
                throw new FormatException("JSON 字符串缺少左引号");
            }
            index++;
            StringBuilder builder = new StringBuilder();
            while (index < s.Length)
            {
                char c = s[index++];
                if (c == '"')
                {
                    return builder.ToString();
                }
                if (c == '\\')
                {
                    if (index >= s.Length)
                    {
                        throw new FormatException("JSON 字符串转义未结束");
                    }
                    char escape = s[index++];
                    switch (escape)
                    {
                        case '"': builder.Append('"'); break;
                        case '\\': builder.Append('\\'); break;
                        case '/': builder.Append('/'); break;
                        case 'b': builder.Append('\b'); break;
                        case 'f': builder.Append('\f'); break;
                        case 'n': builder.Append('\n'); break;
                        case 'r': builder.Append('\r'); break;
                        case 't': builder.Append('\t'); break;
                        case 'u':
                            if (index + 4 > s.Length)
                            {
                                throw new FormatException("JSON Unicode 转义不完整");
                            }
                            int code = 0;
                            for (int k = 0; k < 4; k++)
                            {
                                int hex = HexValue(s[index++]);
                                if (hex < 0)
                                {
                                    throw new FormatException("JSON Unicode 转义包含非法字符");
                                }
                                code = (code << 4) | hex;
                            }
                            builder.Append((char)code);
                            break;
                        default:
                            throw new FormatException("JSON 字符串包含未知转义 '" + escape + "'");
                    }
                }
                else
                {
                    if (c < 0x20)
                    {
                        throw new FormatException("JSON 字符串包含控制字符");
                    }
                    builder.Append(c);
                }
            }
            throw new FormatException("JSON 字符串未闭合");
        }

        private static object ParseNumber(string s, ref int index)
        {
            int start = index;
            if (s[index] == '-')
            {
                index++;
            }
            if (index >= s.Length)
            {
                throw new FormatException("JSON 数字不完整");
            }
            if (s[index] == '0')
            {
                index++;
            }
            else if (s[index] >= '1' && s[index] <= '9')
            {
                while (index < s.Length && s[index] >= '0' && s[index] <= '9')
                {
                    index++;
                }
            }
            else
            {
                throw new FormatException("JSON 数字格式无效");
            }
            if (index < s.Length && s[index] == '.')
            {
                index++;
                if (index >= s.Length || s[index] < '0' || s[index] > '9')
                {
                    throw new FormatException("JSON 小数格式无效");
                }
                while (index < s.Length && s[index] >= '0' && s[index] <= '9')
                {
                    index++;
                }
            }
            if (index < s.Length && (s[index] == 'e' || s[index] == 'E'))
            {
                index++;
                if (index < s.Length && (s[index] == '+' || s[index] == '-'))
                {
                    index++;
                }
                if (index >= s.Length || s[index] < '0' || s[index] > '9')
                {
                    throw new FormatException("JSON 指数格式无效");
                }
                while (index < s.Length && s[index] >= '0' && s[index] <= '9')
                {
                    index++;
                }
            }
            string token = s.Substring(start, index - start);
            double number;
            if (!double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out number) ||
                double.IsNaN(number) || double.IsInfinity(number))
            {
                throw new FormatException("JSON 数字超出范围: " + token);
            }
            return number;
        }

        private static void ExpectLiteral(string s, ref int index, string literal)
        {
            if (index + literal.Length > s.Length ||
                string.CompareOrdinal(s, index, literal, 0, literal.Length) != 0)
            {
                throw new FormatException("JSON 字面量无效，位置 " + index);
            }
            index += literal.Length;
        }

        private static void SkipWhitespace(string s, ref int index)
        {
            while (index < s.Length)
            {
                char c = s[index];
                if (c == ' ' || c == '\t' || c == '\n' || c == '\r')
                {
                    index++;
                }
                else
                {
                    break;
                }
            }
        }

        private static int HexValue(char c)
        {
            if (c >= '0' && c <= '9') return c - '0';
            if (c >= 'a' && c <= 'f') return c - 'a' + 10;
            if (c >= 'A' && c <= 'F') return c - 'A' + 10;
            return -1;
        }
    }
}
