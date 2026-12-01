using PharmaLedger.Api.Domain;

namespace PharmaLedger.Api.Data;

public static class DbSeeder
{
    /// <summary>Minimal chart of accounts used by the automatic invoice postings. Adjust to your company's COA.</summary>
    public static void Seed(AppDbContext db)
    {
        if (db.Accounts.Any()) return;

        static Account A(string code, string name, AccountType type) =>
            new() { Id = Guid.NewGuid(), Code = code, Name = name, Type = type };

        db.Accounts.AddRange(
            A("1000", "Bank", AccountType.Asset),
            A("1200", "Accounts Receivable", AccountType.Asset),
            A("1300", "Inventory", AccountType.Asset),
            A("1400", "GST Input Credit", AccountType.Asset),
            A("2000", "Accounts Payable", AccountType.Liability),
            A("2200", "GST Output Payable", AccountType.Liability),
            A("3000", "Owner's Equity", AccountType.Equity),
            A("4000", "Sales Revenue", AccountType.Revenue),
            A("5000", "Cost of Goods Sold", AccountType.Expense));

        db.SaveChanges();
    }
}
