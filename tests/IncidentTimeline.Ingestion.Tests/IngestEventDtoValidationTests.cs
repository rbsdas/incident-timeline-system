using System.ComponentModel.DataAnnotations;
using IncidentTimeline.Ingestion.Dtos;

namespace IncidentTimeline.Ingestion.Tests;

public class IngestEventDtoValidationTests
{
    [Fact]
    public void ValidDto_PassesValidation()
    {
        var dto = ValidDto();
        Assert.Empty(Validate(dto));
    }

    [Theory]
    [InlineData(nameof(IngestEventDto.Timestamp))]
    [InlineData(nameof(IngestEventDto.Source))]
    [InlineData(nameof(IngestEventDto.Service))]
    [InlineData(nameof(IngestEventDto.Type))]
    [InlineData(nameof(IngestEventDto.Message))]
    public void MissingRequiredField_FailsValidation(string fieldName)
    {
        var dto = ValidDto();

        // Set the field to null/empty to simulate missing
        typeof(IngestEventDto).GetProperty(fieldName)!.SetValue(dto, null);

        var errors = Validate(dto);
        Assert.Contains(errors, e => e.MemberNames.Contains(fieldName));
    }

    [Fact]
    public void AnomalyAbsent_PassesValidation()
    {
        var dto = ValidDto();
        dto.Anomaly = null;

        Assert.Empty(Validate(dto));
    }

    [Fact]
    public void AnomalyPresent_PassesValidation()
    {
        var dto = ValidDto();
        dto.Anomaly = true;

        Assert.Empty(Validate(dto));
    }

    private static List<ValidationResult> Validate(IngestEventDto dto)
    {
        var results = new List<ValidationResult>();
        Validator.TryValidateObject(dto, new ValidationContext(dto), results, validateAllProperties: true);
        return results;
    }

    private static IngestEventDto ValidDto() => new()
    {
        Timestamp = "2024-03-15T14:03:00Z",
        Source = "logs",
        Service = "payment-api",
        Type = "info",
        Message = "Health check passed."
    };
}
