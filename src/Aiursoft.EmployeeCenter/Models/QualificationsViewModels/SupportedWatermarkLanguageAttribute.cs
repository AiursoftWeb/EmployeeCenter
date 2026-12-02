using System.ComponentModel.DataAnnotations;
using Aiursoft.EmployeeCenter.Services;

namespace Aiursoft.EmployeeCenter.Models.QualificationsViewModels;

public sealed class SupportedWatermarkLanguageAttribute() : ValidationAttribute("Select a supported watermark language.")
{
    public override bool IsValid(object? value) =>
        value is string language && QualificationWatermarkService.IsSupportedWatermarkLanguage(language);
}
