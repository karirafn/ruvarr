using Ruvarr.LibraryCheck;

using Shouldly;

namespace Ruvarr.UnitTests.LibraryCheck;

public sealed class LibraryCheckFramesTests : IDisposable
{
    private readonly string _directory = FakeEdgeFrames.NewDirectory();
    private readonly LibraryCheckFrames _sut;

    public LibraryCheckFramesTests() => _sut = FakeEdgeFrames.Store(_directory);

    public void Dispose() => FakeEdgeFrames.DeleteDirectory(_directory);

    private string WrittenFrame(string text)
    {
        string folder = Directory.CreateDirectory(_sut.NewWorkFolder()).FullName;
        string path = Path.Combine(folder, "000.jpg");
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public void Keep_MovesTheFrameUnderItsIdentifierInTheFramesDirectory()
    {
        // Arrange
        string frame = WrittenFrame("picture");

        // Act
        LibraryCheckFrameId id = _sut.Keep(frame)!.Value;

        // Assert
        _sut.PathOf(id).ShouldBe(Path.Combine(_directory, $"{id.Value:N}.jpg"));
        File.ReadAllText(_sut.PathOf(id)).ShouldBe("picture");
        File.Exists(frame).ShouldBeFalse();
    }

    [Fact]
    public void Keep_MissingFrame_GivesNoIdentifier()
    {
        // Arrange
        string frame = WrittenFrame("picture");
        File.Delete(frame);

        // Act & Assert
        _sut.Keep(frame).ShouldBeNull();
    }

    [Fact]
    public void Keep_NoFrame_GivesNoIdentifier() =>
        _sut.Keep(null).ShouldBeNull();

    [Fact]
    public void Delete_RemovesOnlyTheGivenFrames()
    {
        // Arrange
        LibraryCheckFrameId gone = _sut.Keep(WrittenFrame("a"))!.Value;
        LibraryCheckFrameId kept = _sut.Keep(WrittenFrame("b"))!.Value;

        // Act
        _sut.Delete([gone]);

        // Assert
        File.Exists(_sut.PathOf(gone)).ShouldBeFalse();
        File.Exists(_sut.PathOf(kept)).ShouldBeTrue();
    }

    [Fact]
    public void Clear_RemovesEveryFrameAndWorkFolder()
    {
        // Arrange
        LibraryCheckFrameId id = _sut.Keep(WrittenFrame("a"))!.Value;
        WrittenFrame("left behind");

        // Act
        _sut.Clear();

        // Assert
        File.Exists(_sut.PathOf(id)).ShouldBeFalse();
        Directory.Exists(_directory).ShouldBeFalse();
    }

    [Theory]
    [InlineData("../settings")]
    [InlineData("0123456789abcdef0123456789abcdef.jpg")]
    [InlineData("01234567-89ab-cdef-0123-456789abcdef")]
    public void Identifier_AcceptsOnlyThirtyTwoHexadecimalDigits(string text) =>
        LibraryCheckFrameId.TryParse(text, out _).ShouldBeFalse();

    [Fact]
    public void Identifier_ReadsWhatItWrites()
    {
        // Arrange
        LibraryCheckFrameId id = LibraryCheckFrameId.New();

        // Act & Assert
        LibraryCheckFrameId.TryParse(id.ToString(), out LibraryCheckFrameId parsed).ShouldBeTrue();
        parsed.ShouldBe(id);
    }
}
