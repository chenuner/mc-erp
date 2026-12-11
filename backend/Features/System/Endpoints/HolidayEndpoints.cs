using System.ComponentModel.DataAnnotations;
using MC.Erp.Features.System.Entities;
using MC.Erp.Features.System.Services;
using Microsoft.AspNetCore.Http.HttpResults;

namespace MC.Erp.Features.System.Endpoints;

public static class HolidayEndpoints
{
    public static void MapHolidayEndpoints(this RouteGroupBuilder group)
    {
        group.MapGet("/holidays", ListAsync).RequireAuthorization("admin");
        group.MapGet("/holidays/settings", GetSettingsAsync).RequireAuthorization("admin");
        group.MapPut("/holidays/settings", SaveSettingsAsync).RequireAuthorization("admin");
        group.MapPost("/holidays/sync", SyncAsync).RequireAuthorization("admin");
        group.MapPost("/holidays", CreateAsync).RequireAuthorization("admin");
        group.MapPut("/holidays/{id:guid}", UpdateAsync).RequireAuthorization("admin");
        group.MapDelete("/holidays/{id:guid}", DeleteAsync).RequireAuthorization("admin");
    }

    private static async Task<Ok<List<HolidayDto>>> ListAsync(int year, HolidayCalendarService service,
        CancellationToken ct = default)
    {
        var holidays = await service.ListAsync(year, ct);
        return TypedResults.Ok(holidays.Select(ToDto).ToList());
    }

    private static async Task<Ok<HolidaySettingsDto>> GetSettingsAsync(int year, HolidayCalendarService service,
        CancellationToken ct = default)
    {
        var (useWinterSolstice, date) = await service.GetSettingsAsync(year, ct);
        return TypedResults.Ok(new HolidaySettingsDto(year, useWinterSolstice, date));
    }

    private static async Task<Ok<HolidaySettingsDto>> SaveSettingsAsync(SaveHolidaySettingsRequest request,
        HolidayCalendarService service, CancellationToken ct = default)
    {
        var setting = await service.SaveSettingsAsync(request.Year, request.UseWinterSolstice,
            request.WinterSolsticeDate, ct);
        return TypedResults.Ok(new HolidaySettingsDto(setting.Year, setting.UseWinterSolstice,
            setting.WinterSolsticeDate));
    }

    private static async Task<Ok<SyncHolidaysResult>> SyncAsync(SyncHolidaysRequest request,
        HolidayCalendarService service, CancellationToken ct = default)
    {
        var outcome = await service.SyncAsync(request.Year, request.UseWinterSolstice, request.WinterSolsticeDate, ct);
        var holidays = await service.ListAsync(request.Year, ct);
        return TypedResults.Ok(new SyncHolidaysResult(outcome.Inserted, outcome.Expired, outcome.Warnings,
            holidays.Select(ToDto).ToList()));
    }

    private static async Task<Created<HolidayDto>> CreateAsync(HolidayRequest request,
        HolidayCalendarService service, CancellationToken ct = default)
    {
        var holiday = await service.CreateAsync(request.Date, request.Name, request.Enabled, ct);
        return TypedResults.Created($"/api/system/holidays/{holiday.Id}", ToDto(holiday));
    }

    private static async Task<Results<Ok<HolidayDto>, NotFound>> UpdateAsync(Guid id, HolidayRequest request,
        HolidayCalendarService service, CancellationToken ct = default)
    {
        var holiday = await service.UpdateAsync(id, request.Date, request.Name, request.Enabled, ct);
        return holiday is null ? TypedResults.NotFound() : TypedResults.Ok(ToDto(holiday));
    }

    private static async Task<Results<NoContent, NotFound>> DeleteAsync(Guid id, HolidayCalendarService service,
        CancellationToken ct = default)
        => await service.DeleteAsync(id, ct) ? TypedResults.NoContent() : TypedResults.NotFound();

    private static HolidayDto ToDto(Holiday holiday) => new(
        holiday.Id,
        holiday.Date,
        holiday.Name,
        holiday.Kind == HolidayKind.Statutory ? "statutory" : "public",
        holiday.Enabled,
        holiday.Source == HolidaySource.Ical ? "ical" : "manual");
}

// DTOs
public sealed record HolidayDto(Guid Id, DateOnly Date, string Name, string Kind, bool Enabled, string Source);

public sealed record HolidaySettingsDto(int Year, bool UseWinterSolstice, DateOnly? WinterSolsticeDate);

public sealed record SaveHolidaySettingsRequest(int Year, bool UseWinterSolstice, DateOnly? WinterSolsticeDate);

public sealed record SyncHolidaysRequest(int Year, bool UseWinterSolstice, DateOnly? WinterSolsticeDate);

public sealed record HolidayRequest([Required] DateOnly Date, [Required, MaxLength(50)] string Name,
    bool Enabled = true);

public sealed record SyncHolidaysResult(int Inserted, int Expired, IReadOnlyList<string> Warnings,
    IReadOnlyList<HolidayDto> Holidays);
