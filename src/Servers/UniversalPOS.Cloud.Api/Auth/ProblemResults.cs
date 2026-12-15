using Microsoft.AspNetCore.Mvc;
using UniversalPOS.Application.Devices;

namespace UniversalPOS.Cloud.Api.Auth;

internal static class ProblemResults
{
    public static ObjectResult From(ControllerBase controller, CloudRequestException ex) =>
        controller.Problem(detail: ex.Message, statusCode: ex.StatusCode is >= 400 and < 600 ? ex.StatusCode : 400,
            type: string.IsNullOrEmpty(ex.ProblemType) ? null : ex.ProblemType,
            title: ex.StatusCode switch
            {
                401 => "Unauthorized",
                404 => "Not found",
                409 => "Conflict",
                _ => "Request refused",
            });
}
