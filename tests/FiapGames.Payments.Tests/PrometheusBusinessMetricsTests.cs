using System.Text;
using FiapGames.Contracts;
using FiapGames.Payments.Api.Infrastructure.Telemetry;
using Prometheus;

namespace FiapGames.Payments.Tests;

public class PrometheusBusinessMetricsTests
{
    private static async Task<string> Export(CollectorRegistry registry)
    {
        using var stream = new MemoryStream();
        await registry.CollectAndExportAsTextAsync(stream);
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static (PrometheusBusinessMetrics Metrics, CollectorRegistry Registry) Create()
    {
        var registry = Metrics.NewCustomRegistry();
        return (new PrometheusBusinessMetrics(Metrics.WithCustomRegistry(registry)), registry);
    }

    [Fact]
    public async Task Every_series_exists_at_zero_before_the_first_event()
    {
        var (_, registry) = Create();

        var text = await Export(registry);

        foreach (var gateway in new[] { "simulated", "abacatepay", "mercadopago", "unknown" })
        {
            Assert.Contains($"fiapgames_payments_finalized_total{{gateway=\"{gateway}\",status=\"approved\"}} 0", text);
            Assert.Contains($"fiapgames_payments_finalized_total{{gateway=\"{gateway}\",status=\"rejected\"}} 0", text);
            Assert.Contains($"fiapgames_payment_gateway_attempts_total{{gateway=\"{gateway}\",result=\"success\"}} 0", text);
            Assert.Contains($"fiapgames_payment_gateway_attempts_total{{gateway=\"{gateway}\",result=\"error\"}} 0", text);
        }
    }

    [Fact]
    public async Task An_event_increments_only_its_own_series()
    {
        var (metrics, registry) = Create();

        metrics.PaymentFinalized("simulated", PaymentStatus.Approved);
        metrics.PaymentFinalized("simulated", PaymentStatus.Approved);
        metrics.PaymentFinalized("abacatepay", PaymentStatus.Rejected);
        metrics.PaymentGatewayAttempt("abacatepay", success: false);

        var text = await Export(registry);
        Assert.Contains("fiapgames_payments_finalized_total{gateway=\"simulated\",status=\"approved\"} 2", text);
        Assert.Contains("fiapgames_payments_finalized_total{gateway=\"simulated\",status=\"rejected\"} 0", text);
        Assert.Contains("fiapgames_payments_finalized_total{gateway=\"abacatepay\",status=\"rejected\"} 1", text);
        Assert.Contains("fiapgames_payment_gateway_attempts_total{gateway=\"abacatepay\",result=\"error\"} 1", text);
        Assert.Contains("fiapgames_payment_gateway_attempts_total{gateway=\"abacatepay\",result=\"success\"} 0", text);
    }

    [Theory]
    [InlineData("SIMULATED", "simulated")]
    [InlineData(" MercadoPago ", "mercadopago")]
    [InlineData("some-future-gateway", "unknown")]
    [InlineData("", "unknown")]
    [InlineData(null, "unknown")]
    public async Task Gateway_label_is_normalized_and_unknown_names_collapse_to_unknown(string? input, string expected)
    {
        var (metrics, registry) = Create();

        metrics.PaymentFinalized(input!, PaymentStatus.Approved);

        Assert.Equal(expected, PrometheusBusinessMetrics.Normalize(input));
        Assert.Contains($"fiapgames_payments_finalized_total{{gateway=\"{expected}\",status=\"approved\"}} 1", await Export(registry));
    }

    [Fact]
    public async Task Arbitrary_gateway_names_never_create_new_series()
    {
        var (metrics, registry) = Create();
        var before = (await Export(registry)).Split('\n').Count(l => l.StartsWith("fiapgames_"));

        for (var i = 0; i < 20; i++) metrics.PaymentFinalized("gw-" + Guid.NewGuid(), PaymentStatus.Rejected);

        Assert.Equal(before, (await Export(registry)).Split('\n').Count(l => l.StartsWith("fiapgames_")));
    }
}
