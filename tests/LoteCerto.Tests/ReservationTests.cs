using LoteCerto.Core;
using Xunit;

namespace LoteCerto.Tests;

public sealed class ReservationTests
{
    [Theory]
    [InlineData(" pc-123 ", "PC-123")]
    [InlineData("obra/15", "OBRA/15")]
    [InlineData(null, null)]
    public void NormalizesOrderNumbers(string? input, string? expected) =>
        Assert.Equal(expected, ReservationService.NormalizeOrder(input));

    [Theory]
    [InlineData(false, "PC-123", 4, ReserveOutcome.Replayed)]
    [InlineData(true, "PC-123", 4, ReserveOutcome.KeyConflict)]
    [InlineData(false, "PC-124", 4, ReserveOutcome.KeyConflict)]
    [InlineData(false, "PC-123", 5, ReserveOutcome.KeyConflict)]
    public void OnlyTheSameReservationCanReplay(bool otherLot, string order, int boxes, ReserveOutcome expected)
    {
        var reservation = new Reservation
        {
            Id = Guid.NewGuid(), LotId = Guid.NewGuid(), OrderNumber = "PC-123", Boxes = 4
        };

        var result = ReservationService.Compare(reservation, otherLot ? Guid.NewGuid() : reservation.LotId, order, boxes);
        Assert.Equal(expected, result.Outcome);
        if (expected == ReserveOutcome.Replayed)
            Assert.Same(reservation, result.Reservation);
    }
}

