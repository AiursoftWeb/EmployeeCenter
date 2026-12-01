using Aiursoft.AiurProtocol.Models;
using Aiursoft.AiurProtocol.Server;
using Microsoft.AspNetCore.Mvc;

namespace Aiursoft.EmployeeCenter.Controllers.Api;

internal static class ApiProtocolExtensions
{
    /// <summary>
    /// Returns an AiurProtocol InvalidInput payload as <see cref="AiurCollection{T}"/> so that
    /// <see cref="Aiursoft.AiurProtocol.Services.AiurProtocolClient"/> deserializes it cleanly
    /// into <see cref="Aiursoft.AiurProtocol.Exceptions.AiurBadApiInputException"/>.
    /// </summary>
    public static IActionResult InvalidInput(this ControllerBase controller, string message) =>
        controller.Protocol(new AiurCollection<string>([message])
        {
            Code = Code.InvalidInput,
            Message = message
        });
}
