namespace PhotoLibrary.Backup.Engine;

/// <summary>
/// The two numbers of "Sending 5 of 669": the place of the item being sent among all the items of the run. The total is never
/// smaller than the place (a number above the total would look wrong), and the place is at least 1.
/// </summary>
internal readonly record struct SendingNumber(int Number, int Total)
{
    public static SendingNumber Of(int place, int total)
    {
        var number = Math.Max(1, place);
        return new SendingNumber(number, Math.Max(total, number));
    }
}
