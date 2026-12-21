using TypoSwitch;
using Xunit;

namespace TypoSwitch.Tests;

public class DetectorTests
{
    private readonly Detector _detector = new();

    [Theory]
    [InlineData("ghbdtn")]
    [InlineData("cgfcb,j")]
    [InlineData("j,ob[")]
    [InlineData("rjytxyj")]
    public void FixesRussianTypedInEnglishLayout(string word)
    {
        var result = _detector.Analyze(word);
        Assert.True(result.ShouldSwitch, result.ToString());
        Assert.Contains(result.Converted, ch => ch is >= 'а' and <= 'я' or 'ё' or >= 'А' and <= 'Я' or 'Ё');
    }

    [Theory]
    [InlineData("руддщ")]
    [InlineData("здуфыу")]
    [InlineData("зкште")]
    public void FixesEnglishTypedInRussianLayout(string word)
    {
        Assert.True(_detector.ShouldSwitch(word), _detector.Analyze(word).ToString());
    }

    [Theory]
    [InlineData("hello")]
    [InlineData("thanks")]
    [InlineData("please")]
    [InlineData("keyboard")]
    [InlineData("print")]
    [InlineData("because")]
    public void KeepsCorrectEnglish(string word) => Assert.False(_detector.ShouldSwitch(word), _detector.Analyze(word).ToString());

    [Theory]
    [InlineData("привет")]
    [InlineData("спасибо")]
    [InlineData("пожалуйста")]
    [InlineData("клавиатура")]
    [InlineData("хорошо")]
    public void KeepsCorrectRussian(string word) => Assert.False(_detector.ShouldSwitch(word), _detector.Analyze(word).ToString());

    [Fact]
    public void ExceptionsAndShortWords()
    {
        Assert.False(_detector.ShouldSwitch("ok"));
        Assert.False(_detector.ShouldSwitch("qwe"));
        Assert.False(_detector.ShouldSwitch("lol"));
        Assert.False(_detector.ShouldSwitch("github"));
    }

    [Fact]
    public void ExtraExceptionIsNotSwitched()
    {
        var detector = new Detector(extraExceptions: ["ghbdtn"]);
        Assert.False(detector.ShouldSwitch("ghbdtn"));
    }

    [Fact]
    public void ExtraKnownWordIsNotSwitched()
    {
        var detector = new Detector(extraKnownWords: ["ghbdtn"]);
        var result = detector.Analyze("ghbdtn");
        Assert.False(result.ShouldSwitch, result.ToString());
        Assert.Equal("known_word", result.Reason);
    }

    [Fact]
    public void ExtraKnownWordHelpsSwitchFromOtherLayout()
    {
        const string word = "blorpt";
        var inverted = Layouts.Invert(word);
        Assert.False(new Detector().ShouldSwitch(inverted));

        var detector = new Detector(extraKnownWords: [word]);
        var result = detector.Analyze(inverted);
        Assert.True(result.ShouldSwitch, result.ToString());
        Assert.Equal(word, result.Converted, ignoreCase: true);
    }

    [Fact]
    public void CommaIsPartOfRussianWord()
    {
        var result = _detector.Analyze("cgfcb,j");
        Assert.True(result.ShouldSwitch, result.ToString());
        Assert.Equal("спасибо", result.Converted);
    }

    [Theory]
    [InlineData("рук", "her")]
    [InlineData("Рук", "her")]
    [InlineData("общих", "job")]
    [InlineData("Общих", "job")]
    [InlineData("гибких", "ubrb")]
    public void KeepsRussianEvenWithLearnedEnglishCandidate(string original, string learned)
    {
        var detector = new Detector(extraKnownWords: [learned]);
        Assert.False(detector.ShouldSwitch(original));
    }

    [Fact]
    public void DigitsAreIgnored()
    {
        Assert.False(_detector.ShouldSwitch("win10"));
        Assert.False(_detector.ShouldSwitch("ghbdtn2"));
    }

    [Theory]
    [InlineData("интерфейс")]
    [InlineData("программирование")]
    public void KeepsRussianNotInDictionary(string word) =>
        Assert.False(_detector.ShouldSwitch(word), _detector.Analyze(word).ToString());

    [Fact]
    public void DoesNotSwitchToNonsenseEnglish()
    {
        var result = _detector.Analyze("интерфейс");
        Assert.False(result.ShouldSwitch, result.ToString());
        Assert.Equal("converted_unknown", result.Reason);
    }
}
