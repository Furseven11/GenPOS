namespace UniversalPOS.Contracts.SelfOrdering;

/// <summary>A customer's phone asks a till something, through the server (docs/SPRINT-19.md, step 3).</summary>
/// <param name="Path">"menu", "photo/…", "price" or "orders".</param>
/// <param name="Phone">What the server knows this phone by: a random cookie.</param>
/// <param name="Address">Where it came from, for the till's limits. The till does not keep it.</param>
public sealed record PhoneCallDto(Guid Id, string Method, string Path, string Phone, string Address, byte[]? Body);

public sealed record PhoneAnswerDto(Guid Id, int Status, string Type, byte[] Body);

/// <summary><c>POST /api/selforder/till</c>: brings the answers to the last calls and waits for new ones.</summary>
/// <param name="Token">The secret part of the QR code this till accepts now.</param>
public sealed record TillPollRequest(string Token, IReadOnlyList<PhoneAnswerDto> Answers);

public sealed record TillPollResponse(IReadOnlyList<PhoneCallDto> Calls);
