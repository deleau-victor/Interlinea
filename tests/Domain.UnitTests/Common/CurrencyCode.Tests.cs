namespace Domain.UnitTests.Common;

public sealed class CurrencyCodeTests
{
    [Theory]
    [Cases("", " ", "aws", "AAAAAA", "eur", "E1R")]
    public void Constructor_WithAnInvalidCode_ThrowsArgumentException(string value)
    {
        // Arrange & Act — empty, blank, lowercase, too long, a digit: the same list as Money.
        Func<CurrencyCode> code = () => new CurrencyCode(value);

        // Assert
        code.Should().ThrowExactly<ArgumentException>().Which.ParamName.Should().Be("value");
    }

    [Fact]
    public void Constructor_WithAValidCode_ExposesIt()
    {
        // Arrange & Act
        var code = new CurrencyCode("PEN");

        // Assert
        code.Value.Should().Be("PEN");
        code.ToString().Should().Be("PEN");
    }

    [Fact]
    public void Equality_ComparesTheCodes()
    {
        // Arrange & Act & Assert — two separately built codes for the same currency are equal.
        new CurrencyCode("EUR").Should().Be(new CurrencyCode("EUR"));
        new CurrencyCode("EUR").Should().NotBe(new CurrencyCode("USD"));
    }

    [Fact]
    public void Default_Value_ThrowsInvalidOperationException()
    {
        // Arrange & Act — a default code never went through the constructor's check.
        Func<string> value = () => default(CurrencyCode).Value;

        // Assert
        value.Should().ThrowExactly<InvalidOperationException>();
    }
}
