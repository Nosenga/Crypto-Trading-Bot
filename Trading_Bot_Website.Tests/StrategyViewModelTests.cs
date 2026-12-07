using System.ComponentModel.DataAnnotations;
using System.Globalization;
using TradingBot.ViewModels;
using Xunit;

namespace Trading_Bot_Website.Tests;

public sealed class StrategyViewModelTests
{
    [Fact]
    public void Decimal_ranges_validate_with_comma_decimal_current_culture()
    {
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture =
                CultureInfo.GetCultureInfo("fr-FR");
            var model = new StrategyViewModel
            {
                Name = "Culture check",
                RiskPerTradePercent = 0.1m
            };
            var results = new List<ValidationResult>();

            var isValid = Validator.TryValidateObject(
                model,
                new ValidationContext(model),
                results,
                validateAllProperties: true);

            Assert.True(isValid, string.Join("; ", results.Select(
                result => result.ErrorMessage)));
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }
}
