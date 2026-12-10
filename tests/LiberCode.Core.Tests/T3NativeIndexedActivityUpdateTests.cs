using System.Collections;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3NativeIndexedActivityUpdateTests
{
    [Fact]
    public void AKeyedRefreshReadsOnlyItsOwnPreviouslyProjectedRow()
    {
        var projection = new ToolActivityProjection();
        var rows = new MeasuredRows();
        for (var index = 0; index < 1200; index++)
        {
            var row = Activity("fixture-" + index);
            Assert.True(projection.Apply(rows, row, row.Id, null, completed: false));
        }

        var untouched = rows[901];
        rows.Reads.Clear();

        Assert.True(projection.Apply(rows, Activity("fixture-17") with { Detail = "updated" },
            "fixture-17", null, completed: true));
        Assert.NotEmpty(rows.Reads);
        Assert.All(rows.Reads, index => Assert.Equal(17, index));
        Assert.InRange(rows.Reads.Count, 1, 3);
        Assert.Equal("updated", rows[17].Detail);
        Assert.Same(untouched, rows[901]);
    }

    private static TurnActivityItem Activity(string id) => new(id, ActivityKind.Tool, "synthetic", "", "00:00");

    private sealed class MeasuredRows : IList<TurnActivityItem>
    {
        private readonly List<TurnActivityItem> _rows = [];
        public List<int> Reads { get; } = [];
        public int Count => _rows.Count;
        public bool IsReadOnly => false;
        public TurnActivityItem this[int index]
        {
            get { Reads.Add(index); return _rows[index]; }
            set => _rows[index] = value;
        }

        public void Add(TurnActivityItem item) => _rows.Add(item);
        public IEnumerator<TurnActivityItem> GetEnumerator() => throw new NotSupportedException();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        public void Clear() => throw new NotSupportedException();
        public bool Contains(TurnActivityItem item) => throw new NotSupportedException();
        public void CopyTo(TurnActivityItem[] array, int index) => throw new NotSupportedException();
        public int IndexOf(TurnActivityItem item) => throw new NotSupportedException();
        public void Insert(int index, TurnActivityItem item) => throw new NotSupportedException();
        public bool Remove(TurnActivityItem item) => throw new NotSupportedException();
        public void RemoveAt(int index) => throw new NotSupportedException();
    }
}
