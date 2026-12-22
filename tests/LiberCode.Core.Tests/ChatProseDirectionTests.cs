using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ChatProseDirectionTests
{
    [Theory]
    [InlineData("اكتب دالة تجمع الأرقام", ProseDirection.RightToLeft)]
    [InlineData("fix the failing test", ProseDirection.LeftToRight)]
    [InlineData("StrictMode: يعيد الـ render مرتين في التطوير", ProseDirection.RightToLeft)]
    [InlineData("translate the label مرحبا for the login screen", ProseDirection.LeftToRight)]
    [InlineData("Done. تم إصلاح المشكلة في الملف الرئيسي", ProseDirection.RightToLeft)]
    [InlineData("هذا مثال على paragraph يحتوي على نص عربي و English words معًا. Arabic text should flow right-to-left while English words like JavaScript, React, and API should remain left-to-right within the same line. الأرقام 1234567890 ورموز مثل @username و #hashtag و 100$ تظهر في الاتجاه الصحيح. هذه جملة لاختبار RTL rendering في المتصفح أو المحرر.", ProseDirection.RightToLeft)]
    public void FrozenSentencesUseThePrimaryLanguage(string text, ProseDirection direction) =>
        Assert.Equal<ProseDirection?>(direction, ChatProseDirection.Resolve(text));

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("1234 — ؟", null)]
    [InlineData("مرحبا — hello", ProseDirection.RightToLeft)]
    [InlineData("hello — مرحبا", ProseDirection.LeftToRight)]
    [InlineData("hello\u200Bمرحبا", ProseDirection.LeftToRight)]
    [InlineData("مرحبا\uFEFFhello hello", ProseDirection.LeftToRight)]
    [InlineData("مرحبا\u0085hello hello", ProseDirection.RightToLeft)]
    [InlineData("\U0001E900", ProseDirection.RightToLeft)]
    [InlineData("مرحبا\nOne two three four five\nوداعا", ProseDirection.RightToLeft)]
    [InlineData("مرحبا؟ hi there", ProseDirection.LeftToRight)]
    [InlineData("مرحبا e.g. one two. وداعا", ProseDirection.LeftToRight)]
    [InlineData("مرحبا e.g.\none two. وداعا", ProseDirection.RightToLeft)]
    public void ReadsOnlyLettersAndHonorsSentenceBoundaries(string? text, ProseDirection? direction) =>
        Assert.Equal(direction, ChatProseDirection.Resolve(text));
}
