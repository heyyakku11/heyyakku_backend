using Yakku.Domain.Entities;

namespace Yakku.Tests;

public class PaymentAttemptWebhookLatencyTests
{
    private static PaymentAttempt NewAttempt() =>
        PaymentAttempt.Create(Guid.NewGuid(), 4900, "INR", DateTime.UtcNow, "pay_123");

    [Fact]
    public void ANewAttempt_HasNoWebhookLatency()
    {
        var attempt = NewAttempt();

        Assert.Null(attempt.WebhookDeliveryLatencyMs);
        Assert.Null(attempt.WebhookProcessingLatencyMs);
    }

    [Fact]
    public void TheLatency_IsRecordedOnce_AndNeverOverwritten()
    {
        var attempt = NewAttempt();

        attempt.RecordWebhookLatency(1200, 80);
        attempt.RecordWebhookLatency(9999, 9999);

        Assert.Equal(1200, attempt.WebhookDeliveryLatencyMs);
        Assert.Equal(80, attempt.WebhookProcessingLatencyMs);
    }

    [Fact]
    public void NegativeLatency_FromClockSkew_BecomesZero()
    {
        var attempt = NewAttempt();

        attempt.RecordWebhookLatency(-500, -3);

        Assert.Equal(0, attempt.WebhookDeliveryLatencyMs);
        Assert.Equal(0, attempt.WebhookProcessingLatencyMs);
    }

    [Fact]
    public void AMissingDeliveryTime_LeavesDeliveryNull_ButKeepsProcessing()
    {
        var attempt = NewAttempt();

        attempt.RecordWebhookLatency(null, 42);

        Assert.Null(attempt.WebhookDeliveryLatencyMs);
        Assert.Equal(42, attempt.WebhookProcessingLatencyMs);
    }
}
