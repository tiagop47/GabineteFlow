namespace GabineteFlow.Application.Dtos;

public sealed record XdCapabilities(
    bool Configured,
    bool CustomerRead,
    bool CustomerWrite = false,
    bool Documents = false,
    bool Pdf = false
);
