using System.Text.Json;
using FluentValidation;
using UniversalPOS.Contracts.Sync;

namespace UniversalPOS.Cloud.Api.Validation;

internal sealed class PushBatchRequestValidator : AbstractValidator<PushBatchRequest>
{
    public const int MaxEventsPerBatch = 500;

    public PushBatchRequestValidator()
    {
        RuleFor(x => x.BatchId).NotEmpty();
        RuleFor(x => x.DeviceId).NotEmpty();
        RuleFor(x => x.Events).NotNull().NotEmpty()
            .Must(e => e.Count <= MaxEventsPerBatch).WithMessage($"A batch may contain at most {MaxEventsPerBatch} events.")
            .Must(e => e.Select(x => x.EventId).Distinct().Count() == e.Count).WithMessage("Event ids must be unique within a batch.");
        RuleForEach(x => x.Events).SetValidator(new SyncEventValidator());
    }

    private sealed class SyncEventValidator : AbstractValidator<SyncEventDto>
    {
        public SyncEventValidator()
        {
            RuleFor(x => x.EventId).NotEmpty();
            RuleFor(x => x.AggregateId).NotEmpty();
            RuleFor(x => x.EventType).NotEmpty().MaximumLength(100).Must(BePlain).WithMessage("The type has characters that are not allowed.");
            RuleFor(x => x.AggregateType).NotEmpty().MaximumLength(100).Must(BePlain).WithMessage("The type has characters that are not allowed.");
            RuleFor(x => x.SchemaVersion).InclusiveBetween(1, 1000);
            RuleFor(x => x.OccurredAt).NotEqual(default(DateTimeOffset));
            RuleFor(x => x.Payload).Must(p => p.ValueKind == JsonValueKind.Object).WithMessage("Payload must be a JSON object.");
        }

        private static bool BePlain(string? type) => type is null || !type.Any(char.IsControl);
    }
}
