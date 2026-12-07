using System.ComponentModel.DataAnnotations;
using TradingBot.Models;

namespace TradingBot.ViewModels;

public class StrategyViewModel
{
    [Required]
    [StringLength(100)]
    public string Name { get; set; } = string.Empty;

    [StringLength(500)]
    public string? Description { get; set; }

    public StrategyType Type { get; set; } = StrategyType.MovingAverageCross;

    [Required]
    [StringLength(20)]
    public string Symbol { get; set; } = "BTCUSDT";

    [Range(typeof(decimal), "1", "50", ParseLimitsInInvariantCulture = true)]
    public decimal StopLossPercent { get; set; } = 2m;

    [Range(typeof(decimal), "1", "100", ParseLimitsInInvariantCulture = true)]
    public decimal TakeProfitPercent { get; set; } = 5m;

    [Range(typeof(decimal), "0.1", "10", ParseLimitsInInvariantCulture = true)]
    public decimal RiskPerTradePercent { get; set; } = 1m;

    [Range(typeof(decimal), "0.01", "1000000000", ParseLimitsInInvariantCulture = true)]
    public decimal MaxPositionSize { get; set; } = 10_000m;

    [StringLength(2000)]
    public string Parameters { get; set; } = "{}";
}
