namespace Api.Bahn;

// Ausschnitt der Antworten von Transitous (MOTIS, openapi.yaml v2.11.4): GET /api/v1/geocode und
// GET /api/v6/plan. Unbekannte Felder ignoriert der Serializer.

public sealed record Treffer(string Id, string Name, string? Country, IReadOnlyList<Gebiet>? Areas);

public sealed record Gebiet(string Name, bool Default);

public sealed record Plan(IReadOnlyList<Reise> Itineraries);

public sealed record Reise(DateTimeOffset StartTime, DateTimeOffset EndTime, IReadOnlyList<Teilstrecke> Legs);

public sealed record Teilstrecke(
    string Mode,
    Ort From,
    Ort To,
    DateTimeOffset StartTime,
    DateTimeOffset EndTime,
    DateTimeOffset ScheduledStartTime,
    DateTimeOffset ScheduledEndTime,
    bool RealTime,
    bool Cancelled = false,
    string? DisplayName = null,
    string? RouteShortName = null,
    string? Headsign = null,
    string? AgencyName = null);

public sealed record Ort(string Name, string? ScheduledTrack = null, string? Track = null, bool Cancelled = false);
