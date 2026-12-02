namespace cl2j.Database.ColdStart;

/// <summary>The row the first query reads: six columns of the common types.</summary>
public class Row
{
    public int Id { get; set; }
    public string Name { get; set; } = null!;
    public decimal Balance { get; set; }
    public bool Active { get; set; }
    public DateTimeOffset CreatedOn { get; set; }
    public string Email { get; set; } = null!;
}
