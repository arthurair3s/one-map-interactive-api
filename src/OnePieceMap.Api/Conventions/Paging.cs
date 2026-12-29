namespace OnePieceMap.Api.Conventions;

// What a list accepts as ?page= and ?pageSize=. Anything else is the caller's mistake, and gets a 400 before it
// reaches the database, where it would be a 500. The last page is as far as (page - 1) * pageSize fits in an int.
public static class Paging
{
    public const int LastPage = 1_000_000;
    public const int LargestSize = 100;
}
