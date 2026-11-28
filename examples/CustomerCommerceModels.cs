#nullable enable

using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace SchemaWorkbench.Examples;

/// <summary>A shopper's profile, order history, shipping addresses, and saved payment reference.</summary>
public sealed class Customer
{
    /// <summary>The unique identifier for the customer profile.</summary>
    [JsonPropertyName("customerId")]
    public required Guid CustomerId { get; init; }

    /// <summary>The customer's full display name.</summary>
    [JsonPropertyName("name")]
    [Required]
    [StringLength(120, MinimumLength = 2)]
    public required string Name { get; init; }

    /// <summary>The contact email address used for order communications.</summary>
    [JsonPropertyName("email")]
    [Required]
    [EmailAddress]
    [StringLength(254)]
    public required string Email { get; init; }

    /// <summary>The customer's order history. An empty list represents a customer with no orders.</summary>
    [JsonPropertyName("orders")]
    [JsonRequired]
    public IReadOnlyList<Order> Orders { get; init; } = [];

    /// <summary>The customer's saved shipping destinations, with at least one address.</summary>
    [JsonPropertyName("shippingAddresses")]
    [JsonRequired]
    [MinLength(1)]
    public IReadOnlyList<ShippingAddress> ShippingAddresses { get; init; } = [];

    /// <summary>The saved payment method and its provider-issued reference.</summary>
    [JsonPropertyName("paymentInfo")]
    public required PaymentInfo PaymentInfo { get; init; }

    /// <summary>The optional membership identifier for the merchant's loyalty program.</summary>
    [JsonPropertyName("loyaltyNumber")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [StringLength(24, MinimumLength = 6)]
    public string? LoyaltyNumber { get; init; }

    /// <summary>Optional customer metadata with up to ten string-valued entries.</summary>
    [JsonPropertyName("metadata")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [MaxLength(10)]
    public IReadOnlyDictionary<string, string>? Metadata { get; init; }
}

/// <summary>A customer order with its purchase details and destination address reference.</summary>
public sealed class Order
{
    /// <summary>The unique identifier for the order.</summary>
    [JsonPropertyName("orderId")]
    public required Guid OrderId { get; init; }

    /// <summary>The time the customer placed the order, including its UTC offset.</summary>
    [JsonPropertyName("placedAt")]
    public required DateTimeOffset PlacedAt { get; init; }

    /// <summary>The line items purchased in this order, with at least one item.</summary>
    [JsonPropertyName("orderItems")]
    [JsonRequired]
    [MinLength(1)]
    public IReadOnlyList<OrderItem> OrderItems { get; init; } = [];

    /// <summary>The order's current stage of fulfillment.</summary>
    [JsonPropertyName("status")]
    public required OrderStatus Status { get; init; }

    /// <summary>The three-letter uppercase currency code for all amounts in this order.</summary>
    [JsonPropertyName("currency")]
    [Required]
    [StringLength(3, MinimumLength = 3)]
    [RegularExpression("[A-Z]{3}")]
    public required string Currency { get; init; }

    /// <summary>The identifier of one of the customer's shipping addresses.</summary>
    [JsonPropertyName("shippingAddressId")]
    public required Guid ShippingAddressId { get; init; }

    /// <summary>The optional timestamp recorded when the order was shipped.</summary>
    [JsonPropertyName("shippedAt")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? ShippedAt { get; init; }

    /// <summary>An optional message from the customer, limited to 500 characters.</summary>
    [JsonPropertyName("customerNote")]
    [StringLength(500)]
    public string? CustomerNote { get; init; }
}

/// <summary>A product and its purchase price at the time the order was placed.</summary>
public sealed class OrderItem
{
    /// <summary>The merchant's stock-keeping identifier for the purchased product.</summary>
    [JsonPropertyName("sku")]
    [Required]
    [StringLength(40, MinimumLength = 3)]
    public required string Sku { get; init; }

    /// <summary>The product name recorded when the order was placed.</summary>
    [JsonPropertyName("name")]
    [Required]
    [StringLength(160, MinimumLength = 1)]
    public required string Name { get; init; }

    /// <summary>The number of units purchased on this line, from 1 to 1,000.</summary>
    [JsonPropertyName("quantity")]
    [Range(1, 1000)]
    public required int Quantity { get; init; }

    /// <summary>The nonnegative price per unit before discounts, in the order's currency.</summary>
    [JsonPropertyName("unitPrice")]
    [Range(typeof(decimal), "0", "999999.99", ParseLimitsInInvariantCulture = true, ConvertValueInInvariantCulture = true)]
    public required decimal UnitPrice { get; init; }

    /// <summary>The optional nonnegative discount for this line, in the order's currency.</summary>
    [JsonPropertyName("discountAmount")]
    [Range(typeof(decimal), "0", "999999.99", ParseLimitsInInvariantCulture = true, ConvertValueInInvariantCulture = true)]
    public decimal? DiscountAmount { get; init; }
}

/// <summary>A shipping destination saved in the customer profile.</summary>
public sealed class ShippingAddress
{
    /// <summary>The saved address identifier used by orders that ship to this destination.</summary>
    [JsonPropertyName("addressId")]
    public required Guid AddressId { get; init; }

    /// <summary>The name of the person or organization receiving the shipment.</summary>
    [JsonPropertyName("recipientName")]
    [Required]
    [StringLength(120, MinimumLength = 2)]
    public required string RecipientName { get; init; }

    /// <summary>The primary delivery address, such as the building number and street name.</summary>
    [JsonPropertyName("line1")]
    [Required]
    [StringLength(160, MinimumLength = 1)]
    public required string Line1 { get; init; }

    /// <summary>Optional delivery details, such as an apartment, suite, or unit number.</summary>
    [JsonPropertyName("line2")]
    [StringLength(100)]
    public string? Line2 { get; init; }

    /// <summary>The city or locality of the delivery address.</summary>
    [JsonPropertyName("city")]
    [Required]
    [StringLength(100, MinimumLength = 1)]
    public required string City { get; init; }

    /// <summary>The optional state, province, or administrative region.</summary>
    [JsonPropertyName("region")]
    [StringLength(100)]
    public string? Region { get; init; }

    /// <summary>The destination postal or ZIP code, including any letters or leading zeros.</summary>
    [JsonPropertyName("postalCode")]
    [Required]
    [StringLength(20, MinimumLength = 2)]
    public required string PostalCode { get; init; }

    /// <summary>The two-letter uppercase destination country or territory code.</summary>
    [JsonPropertyName("countryCode")]
    [Required]
    [StringLength(2, MinimumLength = 2)]
    [RegularExpression("[A-Z]{2}")]
    public required string CountryCode { get; init; }

    /// <summary>Whether the address is marked as the customer's default shipping destination.</summary>
    [JsonPropertyName("isDefault")]
    public bool IsDefault { get; init; }
}

/// <summary>A saved payment method identified by an opaque reference from the payment provider.</summary>
public sealed class PaymentInfo
{
    /// <summary>The opaque token issued by the provider for this saved payment method.</summary>
    [JsonPropertyName("paymentReference")]
    [Required]
    [StringLength(96, MinimumLength = 8)]
    public required string PaymentReference { get; init; }

    /// <summary>The payment service that issued and manages the saved reference.</summary>
    [JsonPropertyName("provider")]
    [Required]
    [StringLength(50, MinimumLength = 2)]
    public required string Provider { get; init; }

    /// <summary>The type of saved payment method associated with the reference.</summary>
    [JsonPropertyName("method")]
    public required PaymentMethod Method { get; init; }

    /// <summary>An optional four-digit display value supplied by the payment provider.</summary>
    [JsonPropertyName("lastFourDigits")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [StringLength(4, MinimumLength = 4)]
    [RegularExpression("[0-9]{4}")]
    public string? LastFourDigits { get; init; }

    /// <summary>The optional identifier of a saved customer address used for billing.</summary>
    [JsonPropertyName("billingAddressId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? BillingAddressId { get; init; }
}

/// <summary>The fulfillment statuses available for an order.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<OrderStatus>))]
public enum OrderStatus
{
    /// <summary>The order was received and is awaiting processing.</summary>
    [JsonStringEnumMemberName("pending")]
    Pending,

    /// <summary>The order is being prepared for shipment.</summary>
    [JsonStringEnumMemberName("processing")]
    Processing,

    /// <summary>The order has been handed to the shipping carrier.</summary>
    [JsonStringEnumMemberName("shipped")]
    Shipped,

    /// <summary>The order has reached its delivery destination.</summary>
    [JsonStringEnumMemberName("delivered")]
    Delivered,

    /// <summary>The order was cancelled and fulfillment has ended.</summary>
    [JsonStringEnumMemberName("cancelled")]
    Cancelled
}

/// <summary>The types of saved payment methods supported by this profile.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PaymentMethod>))]
public enum PaymentMethod
{
    /// <summary>A provider-managed card payment method.</summary>
    [JsonStringEnumMemberName("card")]
    Card,

    /// <summary>A payment method managed by a digital wallet.</summary>
    [JsonStringEnumMemberName("digital_wallet")]
    DigitalWallet,

    /// <summary>A payment method for transfers from a bank account.</summary>
    [JsonStringEnumMemberName("bank_transfer")]
    BankTransfer
}
