#nullable enable

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace SchemaWorkbench.Examples;

[Description("An invoice together with its line items.")]
public sealed class Invoice
{
    [Required]
    [JsonPropertyName("invoice_id")]
    public string Id { get; init; } = "";

    [JsonRequired]
    public DateOnly IssuedOn { get; init; }

    [MinLength(1)]
    public List<InvoiceLine> Lines { get; init; } = [];

    public PaymentState State { get; init; }

    public string? Note { get; init; }

    [JsonIgnore]
    public string InternalReference { get; init; } = "";
}

public sealed class InvoiceLine
{
    [StringLength(40, MinimumLength = 1)]
    public string Description { get; init; } = "";

    [Range(1, 999)]
    public int Quantity { get; init; }
}

[JsonConverter(typeof(JsonStringEnumConverter<PaymentState>))]
public enum PaymentState
{
    Draft,

    [JsonStringEnumMemberName("awaiting_payment")]
    Pending,

    Paid
}
