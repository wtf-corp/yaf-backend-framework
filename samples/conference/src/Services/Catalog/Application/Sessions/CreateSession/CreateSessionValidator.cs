using YAF.Application.Validation;
using YAF.Core.Results;
using YAF.Domain.ValueObjects;
using YAF.Samples.Conference.Catalog.Domain.Sessions;

namespace YAF.Samples.Conference.Catalog.Application.Sessions.CreateSession;

/// <summary>Checks the shape of <see cref="CreateSessionCommand"/>; the session itself checks its invariants.</summary>
internal sealed class CreateSessionValidator : Validator<CreateSessionCommand>
{
    #region validator
    public CreateSessionValidator()
    {
        Rule(x => x.Title).NotEmpty(Session.Errors.TitleRequired).MaxLength(200, Errors.TitleTooLong);
        Rule(x => x.Capacity).InRange(1, 10_000, Errors.CapacityOutOfRange);
        Rule(x => x.Format).Must(code => SessionFormat.All.Any(format => format.Code == code), Errors.UnknownFormat);
        Rule(x => x.Price).Must(price => price >= 0m, Errors.PriceNegative);
        Rule(x => x.Currency).Must(code => code is not null && Currency.FromCode(code).IsSuccess, Errors.UnknownCurrency);
    }
    #endregion

    /// <summary>The errors of the input of <see cref="CreateSessionCommand"/>.</summary>
    internal sealed class Errors : IErrorCatalog
    {
        /// <summary>The title is longer than <c>{MaxLength}</c> characters.</summary>
        public static readonly ErrorDescriptor TitleTooLong = Error.Validation("A session's title has at most {MaxLength} characters.");

        /// <summary>The capacity is outside <c>{Minimum}</c> to <c>{Maximum}</c>.</summary>
        public static readonly ErrorDescriptor CapacityOutOfRange = Error.Validation("A session takes from {Minimum} to {Maximum} attendees.");

        /// <summary>The format code names no format.</summary>
        public static readonly ErrorDescriptor UnknownFormat = Error.Validation("The format is not one of the session formats.");

        /// <summary>The price is below zero.</summary>
        public static readonly ErrorDescriptor PriceNegative = Error.Validation("The price cannot be negative.");

        /// <summary>The currency code names no ISO 4217 currency.</summary>
        public static readonly ErrorDescriptor UnknownCurrency = Error.Validation("The currency is not an ISO 4217 currency code.");

        private Errors()
        {
        }
    }
}
