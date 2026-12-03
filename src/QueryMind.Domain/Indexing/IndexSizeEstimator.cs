using QueryMind.Domain.Statistics;

namespace QueryMind.Domain.Indexing;

/// <summary>Physical size estimate of a B-tree index.</summary>
public sealed record IndexSizeEstimate(long LeafPages, long TotalPages, int Height, int TuplesPerLeafPage, int TupleSizeBytes)
{
    public long SizeBytes => TotalPages * IndexSizeEstimator.BlockSize;
}

/// <summary>
/// Estimates B-tree size from PostgreSQL's on-disk layout: 8 kB pages with a 24-byte page header and a
/// 16-byte B-tree special area, 4-byte line pointers, an 8-byte IndexTupleData header and MAXALIGN(8).
/// Leaf pages are filled up to the default B-tree fillfactor (90%). Deduplication (PG13+) is ignored,
/// which makes the estimate conservative for low-cardinality keys.
/// </summary>
public static class IndexSizeEstimator
{
    public const int BlockSize = 8192;
    public const int PageHeaderSize = 24;
    public const int BtreeSpecialSize = 16;
    public const int LinePointerSize = 4;
    public const int IndexTupleHeaderSize = 8;
    public const int MaxAlign = 8;
    public const double LeafFillFactor = 0.90;
    public const double InnerFillFactor = 0.70;
    public const int DefaultColumnWidth = 8;

    public static IndexSizeEstimate Estimate(IndexCandidate candidate, TableStatistics table)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(table);
        return Estimate(candidate.AllColumns, table);
    }

    public static IndexSizeEstimate Estimate(IEnumerable<string> columns, TableStatistics table)
    {
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(table);
        int dataWidth = 0;
        foreach (string column in columns)
        {
            int width = table.FindColumn(column)?.AverageWidthBytes ?? DefaultColumnWidth;
            dataWidth += width;
        }

        int tupleSize = Align(IndexTupleHeaderSize + dataWidth) + LinePointerSize;
        int usable = BlockSize - PageHeaderSize - BtreeSpecialSize;
        int tuplesPerLeaf = Math.Max(1, (int)Math.Floor(usable * LeafFillFactor / tupleSize));
        int fanout = Math.Max(2, (int)Math.Floor(usable * InnerFillFactor / tupleSize));

        double rows = Math.Max(1, table.RowCount);
        long leafPages = Math.Max(1, (long)Math.Ceiling(rows / tuplesPerLeaf));
        long innerPages = 0;
        int height = 0;
        long level = leafPages;
        while (level > 1)
        {
            level = (long)Math.Ceiling((double)level / fanout);
            innerPages += level;
            height++;
        }

        // + 1 for the metapage.
        return new IndexSizeEstimate(leafPages, leafPages + innerPages + 1, height, tuplesPerLeaf, tupleSize);
    }

    private static int Align(int length) => (length + MaxAlign - 1) / MaxAlign * MaxAlign;
}
