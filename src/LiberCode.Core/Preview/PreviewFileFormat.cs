// Classifier and legacy scoring adapted from T3 Code (packages/shared, 15a3ce8).
/*
MIT License

Copyright (c) 2026 T3 Tools Inc.

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
*/
using System.Text;

namespace LiberCode.Core.Preview;

public enum PreviewFileKind
{
    Unsupported, Text, Markdown, Html, Pdf, Mermaid, Font, Image, Video, Audio,
    Archive, Sqlite, Docx, Xlsx, Pptx, Odt, Ods, Odp, Rtf, Epub, Ipynb
}

/// <summary>Returns metadata hints, not workspace permission, validation, or renderer availability.</summary>
public static class PreviewFileFormat
{
    private static readonly Dictionary<string, (PreviewFileKind Kind, string Mime)> ByExtension =
        new(StringComparer.OrdinalIgnoreCase)
        {
            [".zip"] = (PreviewFileKind.Archive, "application/zip"),
            [".jar"] = (PreviewFileKind.Archive, "application/java-archive"),
            [".tar"] = (PreviewFileKind.Archive, "application/x-tar"),
            [".gz"] = (PreviewFileKind.Archive, "application/gzip"),
            [".tgz"] = (PreviewFileKind.Archive, "application/gzip"),
            [".dmg"] = (PreviewFileKind.Archive, "application/x-apple-diskimage"),
            [".sqlite"] = (PreviewFileKind.Sqlite, "application/vnd.sqlite3"),
            [".sqlite3"] = (PreviewFileKind.Sqlite, "application/vnd.sqlite3"),
            [".db"] = (PreviewFileKind.Sqlite, "application/vnd.sqlite3"),
            [".docx"] = (PreviewFileKind.Docx, "application/vnd.openxmlformats-officedocument.wordprocessingml.document"),
            [".xlsx"] = (PreviewFileKind.Xlsx, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"),
            [".pptx"] = (PreviewFileKind.Pptx, "application/vnd.openxmlformats-officedocument.presentationml.presentation"),
            [".odt"] = (PreviewFileKind.Odt, "application/vnd.oasis.opendocument.text"),
            [".ods"] = (PreviewFileKind.Ods, "application/vnd.oasis.opendocument.spreadsheet"),
            [".odp"] = (PreviewFileKind.Odp, "application/vnd.oasis.opendocument.presentation"),
            [".rtf"] = (PreviewFileKind.Rtf, "application/rtf"),
            [".epub"] = (PreviewFileKind.Epub, "application/epub+zip"),
            [".ipynb"] = (PreviewFileKind.Ipynb, "application/x-ipynb+json"),
            [".pdf"] = (PreviewFileKind.Pdf, "application/pdf"),
            [".htm"] = (PreviewFileKind.Html, "text/html"),
            [".html"] = (PreviewFileKind.Html, "text/html"),
            [".ttf"] = (PreviewFileKind.Font, "font/ttf"),
            [".otf"] = (PreviewFileKind.Font, "font/otf"),
            [".woff"] = (PreviewFileKind.Font, "font/woff"),
            [".woff2"] = (PreviewFileKind.Font, "font/woff2"),
            [".avif"] = (PreviewFileKind.Image, "image/avif"),
            [".bmp"] = (PreviewFileKind.Image, "image/bmp"),
            [".gif"] = (PreviewFileKind.Image, "image/gif"),
            [".heic"] = (PreviewFileKind.Image, "image/heic"),
            [".heif"] = (PreviewFileKind.Image, "image/heif"),
            [".ico"] = (PreviewFileKind.Image, "image/x-icon"),
            [".jpeg"] = (PreviewFileKind.Image, "image/jpeg"),
            [".jpg"] = (PreviewFileKind.Image, "image/jpeg"),
            [".png"] = (PreviewFileKind.Image, "image/png"),
            [".svg"] = (PreviewFileKind.Image, "image/svg+xml"),
            [".tif"] = (PreviewFileKind.Image, "image/tiff"),
            [".tiff"] = (PreviewFileKind.Image, "image/tiff"),
            [".webp"] = (PreviewFileKind.Image, "image/webp"),
            [".avi"] = (PreviewFileKind.Video, "video/x-msvideo"),
            [".mkv"] = (PreviewFileKind.Video, "video/x-matroska"),
            [".mp4"] = (PreviewFileKind.Video, "video/mp4"),
            [".m4v"] = (PreviewFileKind.Video, "video/mp4"),
            [".mov"] = (PreviewFileKind.Video, "video/quicktime"),
            [".webm"] = (PreviewFileKind.Video, "video/webm"),
            [".ogv"] = (PreviewFileKind.Video, "video/ogg"),
            [".mp3"] = (PreviewFileKind.Audio, "audio/mpeg"),
            [".wav"] = (PreviewFileKind.Audio, "audio/wav"),
            [".ogg"] = (PreviewFileKind.Audio, "audio/ogg"),
            [".oga"] = (PreviewFileKind.Audio, "audio/ogg"),
            [".flac"] = (PreviewFileKind.Audio, "audio/flac"),
            [".aac"] = (PreviewFileKind.Audio, "audio/aac"),
            [".m4a"] = (PreviewFileKind.Audio, "audio/mp4"),
            [".opus"] = (PreviewFileKind.Audio, "audio/ogg"),
            [".aiff"] = (PreviewFileKind.Audio, "audio/aiff"),
            [".weba"] = (PreviewFileKind.Audio, "audio/webm"),
            [".webm-audio"] = (PreviewFileKind.Audio, "audio/webm"),
        };

    private static readonly Dictionary<string, PreviewFileKind> ByMime = ByExtension.Values.Distinct()
        .ToDictionary(entry => entry.Mime, entry => entry.Kind, StringComparer.Ordinal);

    private static readonly HashSet<string> TextExtensions = new(
        "txt log json jsonc jsonl ndjson yaml yml toml ini conf config env csv tsv xml css scss sass less js jsx mjs cjs ts tsx mts cts py pyi rb go rs swift kt kts java c h cc cpp hpp cs php sh bash zsh fish sql graphql gql vue svelte r lua ex exs erl hs clj dart diff patch lock properties gradle"
            .Split(' ').Select(value => "." + value), StringComparer.Ordinal);

    private static string LiteralExtension(string path)
    {
        var separator = Math.Max(path.LastIndexOf('/'), path.LastIndexOf('\\'));
        var dot = path.LastIndexOf('.');
        return dot > separator ? path[dot..].ToLowerInvariant() : "";
    }

    public static PreviewFileKind LiteralKind(string path) => ByExtension.GetValueOrDefault(LiteralExtension(path)).Kind;

    public static bool HasWorkspaceEntryHint(string literalPath) =>
        LiteralKind(literalPath) is not (PreviewFileKind.Unsupported or PreviewFileKind.Audio);

    public static string? MimeFromExtension(string extension) => ByExtension.GetValueOrDefault(extension).Mime;

    /// <summary>Consumes an authored string for display classification only. It never opens the reference.</summary>
    public static PreviewFileKind AuthoredMediaKind(string reference)
    {
        var source = reference.Trim();
        if (source.StartsWith('<') && source.EndsWith('>')) source = source[1..^1];
        if (source.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            var end = source.IndexOfAny([';', ',']);
            return end >= 5 ? MediaKind(source[5..end].ToLowerInvariant()) : PreviewFileKind.Unsupported;
        }
        var suffix = source.IndexOfAny(['?', '#']);
        if (suffix >= 0) source = source[..suffix];
        if (source.StartsWith("https:", StringComparison.OrdinalIgnoreCase) ||
            source.StartsWith("http:", StringComparison.OrdinalIgnoreCase) ||
            source.StartsWith("file:", StringComparison.OrdinalIgnoreCase) ||
            source.StartsWith("//", StringComparison.Ordinal))
        {
            if (source.StartsWith("//", StringComparison.Ordinal)) source = "https:" + source;
            if (!Uri.TryCreate(source, UriKind.Absolute, out var uri)) return PreviewFileKind.Unsupported;
            source = uri.AbsolutePath;
        }
        var kind = LiteralKind(Uri.UnescapeDataString(source));
        return kind is PreviewFileKind.Image or PreviewFileKind.Audio or PreviewFileKind.Video ? kind : PreviewFileKind.Unsupported;
    }

    private static PreviewFileKind MediaKind(string mime) =>
        mime.StartsWith("image/", StringComparison.Ordinal) ? PreviewFileKind.Image :
        mime.StartsWith("audio/", StringComparison.Ordinal) ? PreviewFileKind.Audio :
        mime.StartsWith("video/", StringComparison.Ordinal) ? PreviewFileKind.Video : PreviewFileKind.Unsupported;

    public static PreviewFileKind Classify(string name, string? mimeType = null)
    {
        var mime = mimeType?.Split(';', 2)[0].Trim().ToLowerInvariant() ?? "";
        var extension = LiteralExtension(name);
        var literal = LiteralKind(name);
        if (ByMime.TryGetValue(mime, out var declared)) return declared;
        if (mime is "application/x-zip-compressed" or "application/x-java-archive" or "application/x-gzip" or "application/x-compressed-tar")
            return PreviewFileKind.Archive;
        if (mime is "application/x-sqlite" or "application/x-sqlite3") return PreviewFileKind.Sqlite;
        if (mime == "text/rtf") return PreviewFileKind.Rtf;
        if (mime == "text/vnd.mermaid") return PreviewFileKind.Mermaid;
        if (mime is "text/markdown" or "text/x-markdown" || (extension == ".mdx" && mime == "application/x-genesis-32x-rom"))
            return PreviewFileKind.Markdown;
        if (mime.StartsWith("font/", StringComparison.Ordinal) || (extension == ".otf" && mime == "application/vnd.oasis.opendocument.formula-template"))
            return PreviewFileKind.Font;
        if ((extension, mime) is (".tsx", "application/x-tiled-tsx") or (".csv", "application/vnd.ms-excel"))
            return PreviewFileKind.Text;
        if (literal is PreviewFileKind.Docx or PreviewFileKind.Xlsx or PreviewFileKind.Pptx &&
            mime is "application/x-ole-storage" or "application/cdfv2")
            return literal;
        if (literal == PreviewFileKind.Ipynb && mime == "application/json") return literal;
        var generic = mime is "" or "application/octet-stream" or "binary/octet-stream" or "application/unknown" or
            "text/plain" or "video/mp2t" or "video/vnd.dlna.mpeg-tts";
        if (!generic && MediaKind(mime) is not PreviewFileKind.Unsupported and var media) return media;
        if (generic)
        {
            if (literal != PreviewFileKind.Unsupported) return literal;
            if (extension is ".md" or ".markdown" or ".mdown" or ".mkd" or ".mdx") return PreviewFileKind.Markdown;
            if (extension is ".mmd" or ".mermaid") return PreviewFileKind.Mermaid;
            var file = name[(Math.Max(name.LastIndexOf('/'), name.LastIndexOf('\\')) + 1)..].ToLowerInvariant();
            if (TextExtensions.Contains(extension) || file.TrimStart('.').Split('.', 2)[0] is
                "dockerfile" or "makefile" or "gemfile" or "rakefile" or "license" or "readme" or "gitignore" or "gitattributes" or "editorconfig" or "env")
                return PreviewFileKind.Text;
        }
        if (mime.StartsWith("text/", StringComparison.Ordinal) ||
            (mime.StartsWith("application/", StringComparison.Ordinal) &&
             (mime.EndsWith("+json", StringComparison.Ordinal) || mime.EndsWith("+xml", StringComparison.Ordinal) ||
              mime[12..] is "json" or "xml" or "javascript" or "x-javascript" or "yaml" or "x-yaml" or "toml" or
                 "sql" or "typescript" or "x-shellscript" or "x-ruby" or "x-php" or "x-perl" or "x-awk" or "x-csh" or "x-fishscript" or "vnd.dart")))
            return PreviewFileKind.Text;
        return PreviewFileKind.Unsupported;
    }
}

public readonly record struct DecodedPreviewText(string Text, bool Truncated);

public static class PreviewTextDecoder
{
    /// <summary>Separates source rows without rewriting literal Unicode separators, markup, or whitespace.</summary>
    public static string[] SplitSourceLines(ReadOnlySpan<char> source) =>
        source.ToString().Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');

    public const int MaximumBytes = 1024 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    // Frequency lists and selection rule match the upstream GB18030/CP949 detector.
    private const string CommonHanzi = "丁七三不丑且丘丛东丢两个丰串临丹丽举乃久么乎乏乐乔乘九买乱乳乾了二亏互井交产京亮亲人仁仅仆仇今介仍从仓付代令们件价任份仿企伏伐伙会传伦伯估伴但低何佛你佩佳例供侧侯侵便促俄俊俘保俩俱倍倒候借倾假偏健偶偿傅储催傲儒儿充光克免党入全八公六兰共关兵其具典兼内冈册冒军农冠冬冯冰冲决况冷冻净凉凌减凝几凡凤凭凯出击函刀分切刊划列刘刚创初判利别到券刺刻剂前剑剥剧剪副割力劝办功加劣动努劫励劲劳勃勉勒勤勾包匆化北匙匠匹区千半华卑单卖南博卜卡卢即却卵卷卿厂历厉厚去参叉及反发取变叛叠口古句另叫可号吃各合吉吊名后吕吗君否吧吨含启吵吹呆呈告呢呵呼命和咐咳哀品哈哥哦哩哪哭哼唇唉唤唱啊啦喉喊喘喝喷嘉嘛器囊回困固国圈地场均坏块坚坡垂埃埋城培基堆堡堪塞境墓墙墨壁壳处备复多够大夫夸夹夺奇奈奉奋契奔奖奥女奴奶奸好如妇妈妙妨妮妹妻姆姐姑娘娜婆婚媒嫁孔存孟季孤孩宁安宏官定宝客宫害家容宽宾寂寄密富寒察寸对导封将尔尖尘尝就尺尼尽尿局层居屈届屏履岂岗岛岸峰崇崩嵌川工巧巨差己巴币布帕帝带帮常帽幅幕干平年并幻广庆床库底店庙府庞废度康廉廊建开弃弄弗弟弥弱弹强归当录彩彭彻彼径待很律得德必忌忍忙快念忽怀怒怕怖怜急怪恋恐恒恢恨恩恭恰恶恼悄悔患您悲情惊惑惠惧惨惩惯愁感愤慈慌慕慢慧懂懒戈成戒或截戴户房扁才扑打扔扣扩扭扮扯扰扶批承技把抖抗抚抛抢护报披抱抵抹抽担拆拉拍拒拔拘拜拟拦拨括拳拼拿持挂按挡挤挥挨捏捕换据捷掉排掠接控措描插揭搞搬搭摆摩摸撒撤播操擎擦改攻放故敌敏救教敢敦敬敲斑斗料斤斥断方旁旅旗既日旦旧昂昆昌明昏春晃晋晨普景晴晶暖暗暴曲更曹曼朋服朗朝期木末本朴朵机权杆李材村杜杠来杯杰板极构林枚果枪架柏某染柔柜柠查柯柳柴标栏核根格桂框案档桥梁梅梦检棉棋棵楚楼概模横橙欠次欢欧欺款歉歌此步歧歼残段殿毁母每毒比毕毛毫民气氛求汇汉汗江池汽沉沟没河泉泊法泛泡波泥泪洁洛洞津洪活派流浅测济浑浓浩浪浮海润涵淡混清渐渠渡港渴湖溃溜滑滚满滤滴漂漏漠漫潘潜潮澳激灌火灭灯灰灵炉炮点炼烂烈烦热焦然煤燃爆爬爱爵父爸爹片版牌牛牢牧牵犯狂狐狗狠独狸狼猎猛猜猫率玛玫环玲玻班球理琴瑞璃瓜瓶甘甲电男画畅界留略番疆疗疯疲疾病痕癌登白百的皆皇皮盆监盒盖盗盘盟目盯盲盾眉看眠睛督瞧瞪矛短矮矿码破础确碍碰磁磨礼票祭祸禁福离秋科秒秘秦积称程稿穆究穷空穿窃窗立竞竟竭端笔符第笼等答策筹签简管箭篇篷簿籍米类粉粒粗粮粹精糊紧累繁纠红级纪纯纲纳纷纽练经绑结绕绘给络绝继绩绿缓编缝缠缴缺罗罚罢美群翅翠翰翻老考而耐耕耗耳聊联聚聪肉肌肚肝肠股肤肥肩肯肺胆背胖胞胡胶能脆脉脊脑脚脸腊腐腔腹膀膜臂臣臭航般舰舱船良艰艾节芬花芳苍苗若苦范茨茫茶草荐荒荡荣荷莉莫莱莲获菌菜菲萨落葛葡董蒂蒋蒙蓝蔽薄藏虎虑虫蛋蛮蜂蜜融街衡补表衬袋被裁裂裤裹覆见观规览觉角解触警计订认让记讲论访评词诚话诞该请诺读课调谅谋谨谱谷豆豪貌贝负贡财败货贫购贯贵贷贸费贺贾赋赌赐赔赖赛赤赫赴赶起趁超趋趣跌跑距跟跨跪路践踩躲车轨轮软轰轻较辅辆辈辉辑辞辨辩辱边辽达迁过迈近返还进连迟迪迫迷迹逆递逗逻逼遍道遣避邓那邦邻郎部郭都配酒酬酷采里量金鉴钢钩钮钱铃铭铰铺链锅锋锐错锚锦键锯镜长门闭闯间闷闹阁阔队防阶阿附际陆陈降除陪陵隆隔隶难集雇雕零雷霍露霸青静靛非靠面革韩顶顾顿颁领颇颈频颗额颤风飘飞餐饭饱饿馆馈马驰驱驳驾骂骑骗骨高鬼魂魔鲁鲍鸟鸡鸣鸿鹏鹿麦麻黄黎黑默鼓鼻齐齿龄龙";
    private const string CommonHangul = "가각간갈감갑값강갖같개객갱거건걸검것게겠겨격겪견결겼경곁계고곧골곳공과관괄광교구국군굴굵권귀규균그극근글금급기긴길김깁깅깊까깔깜깨꺼껐께꼭꼴꾸꿀꿈뀌뀐뀔뀝끄끊끌끔끝나낙난날남납났낭낮내낸낼냄냅냈너널넓넘넣네넥넷녁년념노녹논놀농높놓뇌누눈눌뉴느는늘능니닌님닙닝다단닫달담답당닿대댓더덕던덜덮데덴델도독돈돌돕동되된될됨됩두둘둡뒤듈드득든듣들듦듬듭듯등디딧딩따딸땅때떠떤떻또똑뛰뛴뛸뜀뜁뜨뜻띄라락란랄람랍랑래랙랜램랩랫략량러런럴럼럽렇레렉렌렛려력련렬렴렵렸령례로록론롤롬롭롱뢰료룡루룬룰룹류률륨르른를름릅리릭린릴림립릿링마막만많말맛망맞맡매맨맹머먹먼멀멈멋메멘며면명몇모목몰몸못묘무묶문묻물뭇뮤뮬므미민밀밋밍및밑바박밖반받발밝밤밥방배백버번벌범법벗베벤벨벽변별병보복본볼봄봅봇봉부북분불붙뷰브블비빈빌빛빠빨빼뺀뺍뻐뽑뿐사삭산살삼상새색샌샘생샷섀서석선설섬섯성세섹센셀셈셋셔션셨셸소속손솔솟송쇠쇼수숙순술숨숫쉬쉼슈스슨슬습승시식신실싫심싱싶싸싹쌍쌓써썼쓰쓴쓸씁씨씩씬아악안앉않알암압았앙앞애액앨앱야약얇양어억언얻얼엄업없엇었에엔엘여역연열엶엽였영옆예오옥온올옮옴옵와완왔왕왜외왼요욕용우운울움웃워원월웠웨웹위유육윤율융으은을음응의이익인일읽잃임입있잊자작잔잘잠잡장재저적전절점접정제젝젠져졌조족존좁종좋좌죄주죽준줄줌줍중줘쥐즈즉즐즘증지직진질짐집징짚짜짝짧째쪼쪽찍차착찬찰참찼창찾채책챌챙처척천철첨첩첫청체쳇쳐초촉촌총최추축출춤춥충춰췄췌취츠측층치칙친칠침칩칭카칵캐캔캘캡커컨컬컴케켓켜켠켤켬켰코콘콜쿄쿠쿼퀘퀴큐크큰클큼큽키킬킵킹타탁탄탈탐탑태택탬탭터턴털테텍텐템토톡톤톱통퇴투툴튀튜트특튼틀티틱틸팀팁팅파판팔팝패팩팬퍼페펴편펼평포폭폰폴폼표푸푼풀품풍퓨프픈플피픽핀필핑하학한할함합핫항해핵핸햇했행향허헌험헤혀혁현혈협혔형혜호혼홀홈홍화확환활황회획횟효후훅훈훌훨휘휴흐흑흔흘흡흥희흰히힌힐힘힙";

    private static readonly HashSet<char> FrequentHangul = new(CommonHangul);
    private static readonly HashSet<char> FrequentHanzi = new(CommonHanzi);

    private static Encoding? Legacy(int codePage, bool strict = true) =>
        CodePagesEncodingProvider.Instance.GetEncoding(codePage, EncoderFallback.ExceptionFallback,
            strict ? DecoderFallback.ExceptionFallback : DecoderFallback.ReplacementFallback);

    private static string DecodeBytes(Encoding encoding, ReadOnlySpan<byte> bytes, bool truncated)
    {
        if (!truncated) return encoding.GetString(bytes);
        var count = encoding.GetDecoder().GetCharCount(bytes, flush: false);
        var chars = new char[count];
        var length = encoding.GetDecoder().GetChars(bytes, chars, flush: false);
        return new string(chars, 0, length);
    }

    /// <summary>
    /// Projects a complete, small search snapshot after strict UTF-8 decoding failed.
    /// Callers must already have classified it as source text and verified the original bytes.
    /// </summary>
    public static string? DecodeMalformedUtf8SearchSnapshot(ReadOnlySpan<byte> bytes)
    {
        // Do not reinterpret malformed explicitly marked text or recognizable binary data.
        if (bytes.Length is < 16 or > 64 * 1024 || bytes.StartsWith("\uFEFF"u8) ||
            bytes is [0xff, 0xfe, ..] or [0xfe, 0xff, ..] ||
            bytes.StartsWith("MZ"u8) || bytes.StartsWith("%PDF-"u8) ||
            bytes.StartsWith("GIF87a"u8) || bytes.StartsWith("GIF89a"u8) || bytes.StartsWith("RIFF"u8))
            return null;

        var ascii = 0;
        foreach (var value in bytes)
        {
            if (value is >= 0x20 and <= 0x7e or (byte)'\t' or (byte)'\r' or (byte)'\n')
                ascii++;
            else if (value < 0xa0) // C0 (including NUL), DEL, or C1 controls
                return null;
        }

        // The search range is in replacement text, not guessed Latin-1. The
        // projection does not change the underlying bytes used to verify a hit.
        return ascii * 100 >= bytes.Length * 85 ? Encoding.UTF8.GetString(bytes) : null;
    }

    public static DecodedPreviewText Decode(ReadOnlySpan<byte> bytes, bool truncated = false)
    {
        truncated |= bytes.Length > MaximumBytes;
        bytes = bytes[..Math.Min(bytes.Length, MaximumBytes)];
        if (bytes.Contains((byte)0)) throw new InvalidDataException("This file contains binary data and cannot be shown as text.");
        if (bytes.StartsWith("\uFEFF"u8)) bytes = bytes[3..];
        try { return new(DecodeBytes(StrictUtf8, bytes, truncated), truncated); }
        catch (DecoderFallbackException utf8Error)
        {
            var chinese = Legacy(54936);
            if (chinese is not null)
            {
                try
                {
                    var selected = chinese;
                    if (Legacy(949) is { } korean && Legacy(54936, strict: false) is { } chineseDetector)
                    {
                        string? koreanText = null;
                        try { koreanText = DecodeBytes(korean, bytes, truncated: true); }
                        catch (DecoderFallbackException) { }
                        if (koreanText is not null)
                        {
                            var hangul = koreanText.Count(c => FrequentHangul.Contains(c));
                            var hanzi = koreanText.Count(c => c is >= '\u4e00' and <= '\u9fff' or >= '\uf900' and <= '\ufaff');
                            hanzi += DecodeBytes(chineseDetector, bytes, truncated: true).Count(c => FrequentHanzi.Contains(c));
                            if (hangul > 1 && hangul > hanzi) selected = korean;
                        }
                    }
                    return new(DecodeBytes(selected, bytes, truncated), truncated);
                }
                catch (DecoderFallbackException) { }
            }
            throw new InvalidDataException("This file is not UTF-8 text. Open it in another app to view its contents.", utf8Error);
        }
    }
}
