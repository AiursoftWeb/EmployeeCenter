using System.ComponentModel.DataAnnotations;
using System.Globalization;
using Microsoft.AspNetCore.Mvc.DataAnnotations;
using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;
using Microsoft.Extensions.Localization;

namespace Aiursoft.EmployeeCenter.Services;

public sealed class InvariantRangeValidationAttributeAdapterProvider : IValidationAttributeAdapterProvider
{
    private readonly ValidationAttributeAdapterProvider _fallback = new();

    public IAttributeAdapter? GetAttributeAdapter(ValidationAttribute attribute, IStringLocalizer? stringLocalizer)
    {
        if (attribute is RangeAttribute range && range.OperandType == typeof(decimal))
        {
            range.ParseLimitsInInvariantCulture = true;
            range.ConvertValueInInvariantCulture = false;
        }
        return _fallback.GetAttributeAdapter(attribute, stringLocalizer);
    }
}
