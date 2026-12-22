namespace CodingAssistant.Domain.Tests;

public sealed class DomainExceptionTests
{
    [Fact]
    public void Printing_shows_the_code_the_cause_types_and_the_places_but_no_message_of_a_cause()
    {
        var printed = Assert.Throws<DomainException>(Fail).ToString();

        Assert.StartsWith("DomainException: " + ErrorCode.InternalError.Code, printed, StringComparison.Ordinal);
        Assert.Contains("caused by InvalidOperationException", printed);
        Assert.Contains("caused by IOException", printed);
        Assert.Contains(nameof(Connect), printed);
        Assert.DoesNotContain("192.0.2.1", printed);
        Assert.DoesNotContain("/home/owner", printed);
    }

    [Fact]
    public void A_wrapped_domain_exception_keeps_its_causes_messages_out_too()
    {
        var wrapped = new InvalidOperationException("Outer", Assert.Throws<DomainException>(Fail));

        Assert.DoesNotContain("192.0.2.1", wrapped.ToString());
    }

    private static void Fail()
    {
        try
        {
            Connect();
        }
        catch (InvalidOperationException error)
        {
            throw new DomainException(ErrorCode.InternalError, error);
        }
    }

    private static void Connect() =>
        throw new InvalidOperationException("No answer from 192.0.2.1", new IOException("/home/owner/file"));
}
