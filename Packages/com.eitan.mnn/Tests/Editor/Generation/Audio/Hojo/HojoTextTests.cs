using NUnit.Framework;

namespace MNN.Unity.Tests
{
    public sealed class HojoTextTests
    {
        [TestCase("今天是2026-11-16。", "今天是二零二六年十一月十六日。")]
        [TestCase("日期2026/01/02，时间08:05:09。", "日期二零二六年一月二日，时间八点零五分零九秒。")]
        [TestCase("2024年2月29日14:30开会。", "二零二四年二月二十九日十四点三十分开会。")]
        [TestCase("总计￥1,234.50，余额-12.05元。", "总计一千二百三十四点五零元，余额负十二点零五元。")]
        [TestCase("价格$12.50，另收€3及£2。", "价格十二点五零美元，另收三欧元及二英镑。")]
        [TestCase("增长+2.5%，下降-0.05%。", "增长百分之正二点五，下降百分之负零点零五。")]
        [TestCase("共10010元，100000001元。", "共一万零一十元，一亿零一元。")]
        [TestCase("编号006，订单12345678901234567890。", "编号零零六，订单一二三四五六七八九零一二三四五六七八九零。")]
        [TestCase("电话13800138000，验证码120030。", "电话一三八零零一三八零零零，验证码一二零零三零。")]
        [TestCase("温度-3.5度，共12个。", "温度负三点五度，共十二个。")]
        [TestCase("全角２０２６／１１／１６，￥１２．５０。", "全角二零二六年十一月十六日，十二点五零元。")]
        [TestCase("中文没有数字。", "中文没有数字。")]
        [TestCase("Hello, world!", "Hello, world!")]
        public void NormalizationPreservesNumericMeaning(string text, string expected)
        {
            Assert.AreEqual(expected, MNNHojoTts.NormalizeText(text));
            Assert.AreEqual(expected, MNNHojoTts.NormalizeText(expected), "Spoken text must be idempotent.");
        }

        [TestCase("2026-11-16", "二零二六年十一月十六日")]
        [TestCase("￥12.50", "十二点五零元")]
        public void ExplicitChineseLanguageHandlesNumericOnlySegments(string text, string expected)
            => Assert.AreEqual(expected, MNNHojoTts.NormalizeText(text, "zh"));

        [TestCase("2026-02-30")]
        [TestCase("2026/13/01")]
        [TestCase("25:70")]
        [TestCase("1.2.3")]
        public void AmbiguousOrInvalidFormatsAreNotReinterpreted(string value)
            => StringAssert.Contains(value, MNNHojoTts.NormalizeText("数据" + value + "。"));
    }
}
