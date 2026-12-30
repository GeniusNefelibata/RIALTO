using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace Rialto
{
    /// <summary>
    /// General-purpose de-obfuscator for Chinese cloud-drive anti-censorship naming tricks:
    /// 1. Emoji substitution (e.g. 🍵 -> 茶, 🌸 -> 花, 🐉 -> 龙; unmapped emojis -> wildcard slot)
    /// 2. Split-character radical recombination (e.g. 艹名 -> 茗, 犭王 -> 狂, 王丨/王丶 -> 玉 variant;
    ///    unmapped standalone radical + char -> wildcard slot)
    /// 3. Inline lowercase/uppercase Pinyin & letter masks (e.g. 玉艹名cha骨, 庆yu年, 是A首A)
    /// </summary>
    public static class TitleDeobfuscator
    {
        // High-frequency standalone radicals that NEVER appear as real standalone words in movie/TV titles.
        private const string StandaloneRadicals = "艹氵亻扌讠钅忄礻衤犭纟辶宀疒阝攵灬刂冫冖勹廴彡爫罒虍";

        private static readonly HashSet<char> RadicalSet = BuildRadicalSet();
        private static readonly Dictionary<string, string> RadicalSplitMap = BuildRadicalSplitMap();
        private static readonly Dictionary<string, string> EmojiMap = BuildEmojiMap();

        private static HashSet<char> BuildRadicalSet()
        {
            var set = new HashSet<char>();
            for (int i = 0; i < StandaloneRadicals.Length; i++) set.Add(StandaloneRadicals[i]);
            return set;
        }

        private static Dictionary<string, string> BuildRadicalSplitMap()
        {
            return new Dictionary<string, string>
            {
                // 艹 (grass radical)
                { "艹名", "茗" }, { "艹茶", "茶" }, { "艹花", "花" }, { "艹兰", "兰" }, { "艹苏", "苏" },
                { "艹莲", "莲" }, { "艹芳", "芳" }, { "艹若", "若" }, { "艹英", "英" }, { "艹荣", "荣" },
                { "艹荒", "荒" }, { "艹药", "药" }, { "艹蓝", "蓝" }, { "艹蓉", "蓉" }, { "艹薇", "薇" },
                { "艹苍", "苍" }, { "艹芽", "芽" }, { "艹莫", "莫" }, { "艹萍", "萍" }, { "艹菊", "菊" },
                { "艹梦", "梦" }, { "艹芝", "芝" }, { "艹芸", "芸" }, { "艹菁", "菁" }, { "艹落", "落" },
                { "艹藏", "藏" }, { "艹薪", "薪" }, { "艹薄", "薄" }, { "艹蕾", "蕾" }, { "艹藤", "藤" },
                { "艹藻", "藻" }, { "艹萧", "萧" }, { "艹燕", "燕" }, { "艹董", "董" }, { "艹蒋", "蒋" },
                { "艹蔡", "蔡" }, { "艹薛", "薛" }, { "艹范", "范" }, { "艹葛", "葛" }, { "艹叶", "叶" },
                { "艹早", "草" }, { "艹化", "花" }, { "艹苗", "苗" }, { "艹苦", "苦" }, { "艹古", "苦" },
                { "艹央", "英" }, { "艹右", "若" }, { "艹方", "芳" }, { "艹平", "苹" }, { "艹采", "菜" },
                { "艹连", "莲" }, { "艹容", "蓉" }, { "艹仓", "苍" }, { "艹分", "芬" }, { "艹芹", "芹" },
                { "艹芒", "芒" }, { "艹亡", "芒" }, { "艹办", "苏" }, { "艹余", "茶" },
                // 氵 (water radical)
                { "氵每", "海" }, { "氵皮", "波" }, { "氵工", "江" }, { "氵可", "河" }, { "氵胡", "湖" },
                { "氵羊", "洋" }, { "氵青", "清" }, { "氵主", "注" }, { "氵台", "治" }, { "氵去", "法" },
                { "氵良", "浪" }, { "氵曼", "漫" }, { "氵流", "流" }, { "氵深", "深" }, { "氵渊", "渊" },
                { "氵温", "温" }, { "氵渡", "渡" }, { "氵潮", "潮" }, { "氵澈", "澈" }, { "氵汉", "汉" },
                { "氵沙", "沙" }, { "氵少", "沙" }, { "氵先", "洗" }, { "氵舌", "活" }, { "氵也", "池" },
                { "氵田", "沺" }, { "氵木", "沐" }, { "氵水", "淼" }, { "氵白", "泊" }, { "氵各", "洛" },
                { "氵唐", "塘" }, { "氵莫", "漠" }, { "氵潜", "潜" }, { "氵沉", "沉" }, { "氵浮", "浮" },
                // 亻 (person radical)
                { "亻尔", "你" }, { "亻也", "他" }, { "亻门", "们" }, { "亻山", "仙" }, { "亻主", "住" },
                { "亻言", "信" }, { "亻本", "体" }, { "亻夹", "侠" }, { "亻圭", "佳" }, { "亻衣", "依" },
                { "亻俊", "俊" }, { "亻保", "保" }, { "亻敖", "傲" }, { "亻专", "传" }, { "亻伤", "伤" },
                { "亻以", "似" }, { "亻可", "何" }, { "亻余", "余" }, { "亻为", "伪" }, { "亻人", "从" },
                { "亻十", "什" }, { "亻二", "仁" }, { "亻化", "化" }, { "亻七", "化" }, { "亻代", "代" },
                { "亻丁", "仃" }, { "亻斤", "近" }, { "亻仑", "伦" }, { "亻半", "伴" }, { "亻申", "伸" },
                { "亻弗", "佛" }, { "亻亭", "停" }, { "亻象", "像" }, { "亻偶", "偶" }, { "亻倾", "倾" },
                // 扌 (hand radical)
                { "扌丁", "打" }, { "扌巴", "把" }, { "扌白", "拍" }, { "扌安", "按" }, { "扌并", "拼" },
                { "扌是", "提" }, { "扌莫", "摸" }, { "扌杀", "杀" }, { "扌手", "拜" }, { "扌包", "抱" },
                { "扌立", "拉" }, { "扌昔", "措" }, { "扌各", "搁" }, { "扌采", "采" }, { "扌探", "探" },
                // 讠 (speech radical)
                { "讠午", "许" }, { "讠舌", "话" }, { "讠兑", "说" }, { "讠青", "请" }, { "讠谁", "谁" },
                { "讠迷", "谜" }, { "讠周", "调" }, { "讠仑", "论" }, { "讠正", "证" }, { "讠寺", "诗" },
                { "讠成", "诚" }, { "讠危", "诡" }, { "讠某", "谋" }, { "讠谣", "谣" }, { "讠己", "记" },
                { "讠义", "议" }, { "讠井", "讲" }, { "讠寸", "讨" }, { "讠上", "让" }, { "讠五", "语" },
                // 钅 (metal radical)
                { "钅丁", "钉" }, { "钅失", "铁" }, { "钅良", "银" }, { "钅同", "铜" }, { "钅交", "铰" },
                { "钅逢", "锋" }, { "钅锁", "锁" }, { "钅真", "镇" }, { "钅竟", "镜" }, { "钅中", "钟" },
                { "钅十", "针" }, { "钅几", "矶" }, { "钅冈", "钢" }, { "钅录", "录" }, { "钅锦", "锦" },
                // 忄 (heart radical)
                { "忄青", "情" }, { "忄生", "性" }, { "忄曼", "慢" }, { "忄京", "惊" }, { "忄县", "悬" },
                { "忄良", "恨" }, { "忄乙", "忆" }, { "忄不", "怀" }, { "忄白", "怕" }, { "忄圣", "怪" },
                { "忄参", "惨" }, { "忄董", "懂" }, { "忄昔", "惜" }, { "忄俞", "愉" }, { "忄荒", "慌" },
                { "忄感", "憾" }, { "忄夬", "快" }, { "忄亡", "忙" }, { "忄寸", "忖" }, { "忄恒", "恒" },
                // 礻 (spirit radical)
                { "礻申", "神" }, { "礻兄", "祝" }, { "礻且", "祖" }, { "礻畐", "福" }, { "礻禁", "禁" },
                { "礻呙", "祸" }, { "礻单", "禅" }, { "礻礼", "礼" }, { "礻土", "社" }, { "礻见", "视" },
                // 犭 (beast radical)
                { "犭良", "狼" }, { "犭瓜", "狐" }, { "犭王", "狂" }, { "犭虫", "独" }, { "犭猎", "猎" },
                { "犭苗", "猫" }, { "犭侯", "猴" }, { "犭师", "狮" }, { "犭狱", "狱" }, { "犭艮", "狠" },
                { "犭句", "狗" }, { "犭者", "猪" }, { "犭青", "猜" }, { "犭孟", "猛" }, { "犭尤", "犹" },
                // 纟 (silk radical)
                { "纟工", "红" }, { "纟录", "绿" }, { "纟色", "绝" }, { "纟卖", "续" }, { "纟冬", "终" },
                { "纟圣", "经" }, { "纟吉", "结" }, { "纟彖", "缘" }, { "纟非", "绯" }, { "纟奇", "绮" },
                { "纟帛", "锦" }, { "纟秀", "绣" }, { "纟缠", "缠" }, { "纟约", "约" }, { "纟己", "纪" },
                { "纟细", "细" }, { "纟织", "织" }, { "纟线", "线" }, { "纟纸", "纸" }, { "纟紫", "紫" },
                // 辶 / 宀 / 疒
                { "辶斤", "近" }, { "辶元", "远" }, { "辶首", "道" }, { "辶米", "迷" }, { "辶追", "追" },
                { "辶寸", "过" }, { "辶不", "还" }, { "辶文", "这" }, { "辶井", "进" }, { "辶大", "达" },
                { "宀女", "安" }, { "宀玉", "宝" }, { "宀子", "字" }, { "宀寸", "守" }, { "宀八", "穴" },
                { "宀元", "完" }, { "宀豕", "家" }, { "宀心", "宁" }, { "宀主", "宅" }, { "宀丁", "宁" }
            };
        }

        private static Dictionary<string, string> BuildEmojiMap()
        {
            return new Dictionary<string, string>
            {
                // Tea / drinks / food
                { "\U0001F375", "茶" }, // 🍵
                { "\U0001FAD6", "茶" }, // 🫖
                { "\u2615", "茶" },     // ☕
                { "\U0001F37A", "酒" }, { "\U0001F377", "酒" }, { "\U0001F376", "酒" }, // 🍺🍷🍶
                { "\U0001F351", "桃" }, // 🍑
                { "\U0001F34E", "果" }, { "\U0001F34F", "果" }, // 🍎🍏
                { "\U0001F350", "梨" }, // 🍐
                { "\U0001F34A", "橘" }, // 🍊
                { "\U0001F347", "葡" }, // 🍇
                { "\U0001F349", "瓜" }, // 🍉
                { "\U0001F352", "樱" }, // 🍒
                { "\U0001F33E", "稻" }, // 🌾
                // Nature / plants / weather
                { "\U0001F339", "花" }, { "\U0001F338", "花" }, { "\U0001F33A", "花" },
                { "\U0001F337", "花" }, { "\U0001F33B", "花" }, { "\U0001F490", "花" }, // 🌹🌸🌺🌷🌻💐
                { "\U0001FAB7", "莲" }, // 🪷
                { "\U0001F33F", "草" }, { "\U0001F343", "叶" }, { "\U0001F331", "芽" }, // 🌿🍃🌱
                { "\U0001F341", "枫" }, { "\U0001F342", "秋" }, // 🍁🍂
                { "\U0001F38B", "竹" }, // 🎋
                { "\U0001F332", "林" }, { "\U0001F333", "树" }, // 🌲🌳
                { "\u2B50", "星" }, { "\U0001F31F", "星" }, { "\u2728", "星" }, // ⭐🌟✨
                { "\U0001F319", "月" }, { "\U0001F315", "月" }, { "\U0001F31B", "月" }, // 🌙🌕🌛
                { "\u2600", "日" }, { "\U0001F31E", "日" }, // ☀🌞
                { "\U0001F525", "火" }, // 🔥
                { "\U0001F4A7", "水" }, { "\U0001F4A6", "水" }, // 💧💦
                { "\U0001F30A", "海" }, // 🌊
                { "\u2744", "雪" }, { "\u26C4", "雪" }, { "\U0001F9CA", "冰" }, // ❄⛄🧊
                { "\u26A1", "雷" }, // ⚡
                { "\U0001F32A", "风" }, // 🌪
                { "\U0001F327", "雨" }, { "\u2614", "雨" }, // 🌧☔
                { "\u2601", "云" }, // ☁
                { "\u26F0", "山" }, { "\U0001F3D4", "山" }, // ⛰🏔
                { "\U0001F30C", "夜" }, // 🌌
                { "\U0001F308", "虹" }, // 🌈
                // Animals
                { "\U0001F409", "龙" }, { "\U0001F432", "龙" }, // 🐉🐲
                { "\U0001F42F", "虎" }, { "\U0001F405", "虎" }, // 🐯🐅
                { "\U0001F98A", "狐" }, // 🦊
                { "\U0001F43A", "狼" }, // 🐺
                { "\U0001F981", "狮" }, // 🦁
                { "\U0001F431", "猫" }, { "\U0001F408", "猫" }, // 🐱🐈
                { "\U0001F436", "狗" }, { "\U0001F415", "狗" }, // 🐶🐕
                { "\U0001F40D", "蛇" }, // 🐍
                { "\U0001F41F", "鱼" }, { "\U0001F420", "鱼" }, // 🐟🐠
                { "\U0001F98B", "蝶" }, // 🦋
                { "\U0001F426", "鸟" }, { "\U0001F54A", "鸽" }, // 🐦🕊
                { "\U0001F985", "鹰" }, // 🦅
                { "\U0001F9A2", "鹅" }, // 🦢
                { "\U0001F99A", "凤" }, // 🦚
                { "\U0001F98C", "鹿" }, // 🦌
                { "\U0001F43B", "熊" }, { "\U0001F43C", "熊" }, // 🐻🐼
                { "\U0001F435", "猴" }, // 🐵
                { "\U0001F430", "兔" }, // 🐰
                { "\U0001F434", "马" }, { "\U0001F40E", "马" }, // 🐴🐎
                { "\U0001F42E", "牛" }, { "\U0001F411", "羊" }, { "\U0001F437", "猪" }, { "\U0001F414", "鸡" },
                { "\U0001F980", "蟹" }, { "\U0001F422", "龟" }, { "\U0001F41D", "蜂" }, { "\U0001F577", "蛛" },
                // Objects / concepts
                { "\U0001F451", "王" }, // 👑
                { "\U0001F48E", "玉" }, // 💎
                { "\u2694", "剑" }, { "\U0001F5E1", "剑" }, // ⚔🗡
                { "\U0001F52A", "刀" }, // 🔪
                { "\u2764", "爱" }, { "\U0001F495", "爱" }, { "\U0001F498", "爱" }, { "\U0001F496", "爱" }, // ❤💕💘💖
                { "\U0001F494", "心" }, // 💔
                { "\U0001F3E0", "家" }, { "\U0001F3E1", "家" }, // 🏠🏡
                { "\U0001F3EF", "宫" }, { "\U0001F3F0", "宫" }, // 🏯🏰
                { "\U0001F47B", "鬼" }, // 👻
                { "\U0001F480", "骨" }, { "\U0001F9B4", "骨" }, // 💀🦴
                { "\U0001FA78", "血" }, // 🩸
                { "\U0001F3AD", "戏" }, // 🎭
                { "\U0001F3B5", "歌" }, { "\U0001F3B6", "歌" }, // 🎵🎶
                { "\U0001F4D6", "书" }, { "\U0001F4DA", "书" }, // 📖📚
                { "\U0001F511", "密" }, // 🔑
                { "\u23F3", "时" }, { "\u23F0", "时" }, // ⏳⏰
                { "\U0001F697", "车" }, { "\u2708", "飞" }, { "\U0001F6A2", "船" }, // 🚗✈🚢
                { "\U0001F48D", "婚" }, { "\U0001F52B", "枪" }, { "\U0001F4A3", "弹" }, // 💍🔫💣
                { "\U0001F4B0", "钱" }, { "\U0001F4B5", "钱" }, // 💰💵
                { "\U0001F48A", "药" }, // 💊
                { "\U0001F56F", "烛" }, { "\U0001F3EE", "灯" }, { "\U0001F514", "铃" }, // 🕯🏮🔔
                { "\U0001FAB6", "羽" }, { "\u2602", "伞" }, // 🪶☂
                { "\U0001F441", "眼" }, { "\U0001F444", "唇" }, { "\U0001F9E0", "脑" } // 👁👄🧠
            };
        }

        public static bool IsStandaloneRadical(char c)
        {
            return RadicalSet.Contains(c);
        }

        public static bool HasEmojiOrRadical(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (RadicalSet.Contains(c)) return true;
                if (char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) return true;
                if ((c >= '\u2600' && c <= '\u27BF') || (c >= '\u2300' && c <= '\u23FF') || c == '\u2B50') return true;
            }
            return false;
        }

        private static string StripVariationSelectors(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '\uFE0F' || c == '\uFE0E' || c == '\u200D' || c == '\u200B') continue;
                sb.Append(c);
            }
            return sb.ToString();
        }

        /// <summary>
        /// Replaces known emojis with Chinese characters and recombines known standalone-radical split pairs
        /// (e.g. 艹名 -> 茗, 🍵 -> 茶). Optionally replaces 王[丨丶、] -> 玉 when wangStrokeToYu is true.
        /// Any unknown emoji or unmapped standalone-radical pair is left intact (or converted to a wildcard marker
        /// when unknownToWildcard is true) for masked title matching.
        /// </summary>
        public static string Deobfuscate(string raw, bool wangStrokeToYu = false, bool unknownToWildcard = false)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            string s = StripVariationSelectors(raw);

            // Step 1: Optional 王[丨丶、] -> 玉 (common anti-censor split of 玉, e.g. 王丨艹名🍵骨 -> 玉茗茶骨)
            if (wangStrokeToYu)
            {
                s = Regex.Replace(s, @"王\s*[丨丶、\|｜](?=\s*[\u4e00-\u9fa5A-Za-z\u2600-\u27BF\uD83C-\uD83E])", "玉");
            }

            // Step 2: Strip anti-censor strokes/bars between CJK/emoji/radical characters
            s = MediaParser.StripCjkAntiCensorSeparators(s);
            // Also strip strokes/bars directly adjacent to emojis or radicals
            s = Regex.Replace(s, @"(?<=[\u4e00-\u9fa5])\s*[丨丶丿乀乁乚乛亅\|｜¦‖╱╲★☆※➕✚✖✕]\s*(?=[\u2600-\u27BF\uD83C-\uD83E])", "");
            s = Regex.Replace(s, @"(?<=[\u2600-\u27BF\uD83C-\uD83E])\s*[丨丶丿乀乁乚乛亅\|｜¦‖╱╲★☆※➕✚✖✕]\s*(?=[\u4e00-\u9fa5])", "");

            // Step 3: Walk codepoints — map emojis & recombine standalone-radical splits
            var sb = new StringBuilder(s.Length);
            int i = 0;
            while (i < s.Length)
            {
                // Surrogate-pair emoji (U+10000..U+10FFFF)
                if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
                {
                    string pair = s.Substring(i, 2);
                    string mapped;
                    if (EmojiMap.TryGetValue(pair, out mapped))
                    {
                        sb.Append(mapped);
                    }
                    else if (unknownToWildcard)
                    {
                        sb.Append('\uFF1F'); // fullwidth wildcard sentinel
                    }
                    else
                    {
                        sb.Append(pair);
                    }
                    i += 2;
                    continue;
                }

                // BMP symbol emoji (☀❄⚡❤⭐⏳...)
                char c = s[i];
                if ((c >= '\u2600' && c <= '\u27BF') || (c >= '\u2300' && c <= '\u23FF') || c == '\u2B50')
                {
                    string sym = c.ToString();
                    string mapped;
                    if (EmojiMap.TryGetValue(sym, out mapped))
                    {
                        sb.Append(mapped);
                    }
                    else if (unknownToWildcard)
                    {
                        sb.Append('\uFF1F');
                    }
                    else
                    {
                        sb.Append(c);
                    }
                    i++;
                    continue;
                }

                // Standalone radical + following CJK component (e.g. 艹名 -> 茗, 艹某 -> wildcard)
                if (RadicalSet.Contains(c))
                {
                    int nextIdx = i + 1;
                    while (nextIdx < s.Length && s[nextIdx] == ' ') nextIdx++;
                    if (nextIdx < s.Length && s[nextIdx] >= '\u4E00' && s[nextIdx] <= '\u9FFF')
                    {
                        string key = new string(new[] { c, s[nextIdx] });
                        string combined;
                        if (RadicalSplitMap.TryGetValue(key, out combined))
                        {
                            sb.Append(combined);
                            i = nextIdx + 1;
                            continue;
                        }
                        if (unknownToWildcard)
                        {
                            sb.Append('\uFF1F');
                            i = nextIdx + 1;
                            continue;
                        }
                    }
                }

                sb.Append(c);
                i++;
            }

            return MediaParser.CollapseSpacedCjk(sb.ToString());
        }

        /// <summary>
        /// Returns 1 or 2 candidate de-obfuscated forms for search & similarity matching.
        /// When 王[丨丶、] is present, emits BOTH the 王->玉 form and the separator-stripped form
        /// so both 王丨艹名🍵骨 (-> 玉茗茶骨) and 王丨牌特工 (-> 王牌特工) match at 1.0!
        /// </summary>
        public static List<string> GetDeobfuscatedVariants(string raw)
        {
            var list = new List<string>();
            if (string.IsNullOrWhiteSpace(raw)) return list;

            bool hasWangStroke = Regex.IsMatch(raw, @"王\s*[丨丶、\|｜]");
            if (hasWangStroke)
            {
                string yuForm = Deobfuscate(raw, true, false).Trim();
                if (!string.IsNullOrEmpty(yuForm)) list.Add(yuForm);
            }
            string baseForm = Deobfuscate(raw, false, false).Trim();
            if (!string.IsNullOrEmpty(baseForm) && !list.Contains(baseForm))
                list.Add(baseForm);

            return list;
        }
    }
}
