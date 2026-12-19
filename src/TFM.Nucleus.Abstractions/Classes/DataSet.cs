using System;
using System.Data;
using TFM.Nucleus.Data;

namespace TFM.Nucleus
{
    public class DataSet : IDisposable
    {
        /// <summary>
        /// Rows are kept in chunks of at most <see cref="ChunkSize"/>, so no array of rows reaches
        /// the large object heap. A chunk starts at <see cref="FirstChunkSize"/> rows and doubles
        /// as rows arrive. It once allocated a 10,000-chunk index and a 10,000-row chunk up front,
        /// and the chunk again at the first row, about 240 KB for every result set however few
        /// rows it held.
        /// </summary>
        private const int ChunkSize = 10000;
        private const int FirstChunkSize = 16;
        private object?[][][] _chunks = new object?[1][][];
        private int _nextRow = 0;
        private bool _disposedValue;

        public readonly string Name;
        public readonly int ColumnCount;

        /// <summary>
        /// The name each value binds to on the entity. A data set read through a table schema is
        /// labelled by property name, which is the column name unless [DatabaseColumn] names the
        /// column otherwise.
        /// </summary>
        public readonly string[] ColumnNames;
        public readonly IDataTableSchema? DataTableSchema = null;


        private ref object?[] CheckedArrayRef(int i)
        {
            // Row RowCount is one past the last: it used to pass and hand back an empty slot, so the
            // caller failed later with a NullReferenceException instead of here.
            if (i < 0 || i >= RowCount)
                throw new IndexOutOfRangeException($"Row {i} is outside the {RowCount} rows of the data set.");
            var (chunk, index) = ArrayIndex(i);
            return ref _chunks[chunk][index];
        }
        private object?[] ArrayAt(int i)
        {
            var (chunk, index) = ArrayIndex(i);
            return _chunks[chunk][index];
        }
        private static (int chunk, int index) ArrayIndex(int i) => i.DivRem(ChunkSize);

        public int RowCount => _nextRow;
        public bool HasData => RowCount > 0;

        /// <summary>The unpaged total row count when the query requested WithTotalCount; otherwise null.</summary>
        public long? TotalRowCount { get; set; }

        /// <summary>
        /// The rows of the query's child collection queries: entry i holds the rows of the
        /// query's LinkedQueries[i], and carries that query's own children the same way.
        /// </summary>
        public List<DataSet> LinkedDataSets { get; } = [];

        public ref object?[] GetNewRow()
        {
            ref object?[] row = ref NextSlot();
            row = new object?[ColumnCount];
            return ref row;
        }
        public void FillNext(object?[] objs)
        {
            if (objs == null || objs.Length != ColumnCount)
                throw new ArgumentException($"Object array length should equal {ColumnCount}");
            NextSlot() = objs;
        }

        /// <summary>The slot of the next row, the chunk that holds it grown or added first.</summary>
        private ref object?[] NextSlot()
        {
            var (chunk, index) = ArrayIndex(_nextRow);
            if (chunk == _chunks.Length)
                Array.Resize(ref _chunks, _chunks.Length * 2);
            ref object?[][] rows = ref _chunks[chunk];
            if (rows == null)
                rows = new object?[FirstChunkSize][];
            else if (index == rows.Length)
                Array.Resize(ref rows, Math.Min(rows.Length * 2, ChunkSize));
            _nextRow++;
            return ref rows[index];
        }

        public static DataSet Initialize(IDataTableSchema? dataTableSchema) => new(dataTableSchema);

        public static DataSet Initialize(string name, string[] columns) => new(name, columns);

        private DataSet(string name, string[] columns, IDataTableSchema? dataTableSchema = null)
        {
            Name = name;
            ColumnNames = columns;
            ColumnCount = ColumnNames.Length;
            DataTableSchema = dataTableSchema;
        }

        private DataSet(IDataTableSchema? dataTableSchema)
        {
            if (dataTableSchema == null)
                throw new ArgumentNullException(nameof(dataTableSchema), "DataTableSchema cannot be null in this constructor");
            Name = dataTableSchema!.TableName;
            ColumnNames = [.. dataTableSchema!.Columns.Select(x => x.PropertySchema.Name)];
            ColumnCount = ColumnNames.Length;
            DataTableSchema = dataTableSchema;
        }

        public NucleusCollection<T> BuildCollection<T>() where T : ICoreObject<T>, new() => NucleusCollection<T>.BuildCollection(this);

        /// <summary>Row <paramref name="i"/> as an object, bound and nothing more.</summary>
        internal T BindRow<T>(int i) where T : ICoreObject<T>, new()
        {
            T obj = new();
            var values = ArrayAt(i);
            for (var c = 0; c < ColumnCount; c++)
                obj.BindValue(ColumnNames[c], values[c]);
            return obj;
        }

        /// <summary>
        /// One object per row, bound and nothing more: no child collection is attached and the
        /// load hook does not run.
        /// </summary>
        [Obsolete("Binds rows without attaching children or running OnAfterLoadFromDB. Load through IObjectDataManager, or use CoreObject<T>.BindDataSet for a flat bind that runs the load hook.")]
        public IEnumerable<T> BindRows<T>() where T : ICoreObject<T>, new() => BindRowsCore<T>();

        internal IEnumerable<T> BindRowsCore<T>() where T : ICoreObject<T>, new()
        {
            if (RowCount == 0)
                return [];
            var objList = new List<T>(RowCount);
            for (int i = 0; i < RowCount; i++)
                objList.Add(BindRow<T>(i));
            return objList;
        }

        /// <inheritdoc cref="BindRows{T}"/>
        [Obsolete("Binds rows without attaching children or running OnAfterLoadFromDB. Load through IObjectDataManager, or use CoreObject<T>.BindDataSet for a flat bind that runs the load hook.")]
        public IEnumerable<T> Bind<T>() where T : ICoreObject<T>, new()
        {
            if (RowCount == 0)
                return [];
            var objList = new List<T>();
            for (int i = 0; i < RowCount; i++)
            {
                T obj = new();
                var row = this[i];
                for (int ii = 0; ii < ColumnCount; ii++)
                {
                    obj.BindValue(ColumnNames[ii], row[ii] ?? null);
                }
                objList.Add(obj);
            }
            return objList;
        }


        public ref struct Column
        {
            private ref DataSet DataSet;
            private readonly int ColumnIndex;
            public string Name => DataSet.ColumnNames[ColumnIndex];

            internal Column(int columnIndex, ref DataSet dataSet)
            {
                DataSet = ref dataSet;
                ColumnIndex = columnIndex;
            }

            public override string ToString()
            {
                return $"{Name}";
            }
        }
        public override string ToString()
        {
            return $"{Name} - {RowCount} Rows";
        }

        protected virtual void Dispose(bool disposing)
        {
            if (!_disposedValue)
            {
                if (disposing)
                {
                    for (int i = 0; i < _chunks.Length; i++)
                    {
                        if (_chunks[i] == null)
                            break;
                        Array.Clear(_chunks[i]);
                        _chunks[i] = null!;
                    }
                    _chunks = null!;
                    _nextRow = 0;
                }
                _disposedValue = true;
            }
        }
        public void Dispose()
        {
            Dispose(disposing: true);
            GC.SuppressFinalize(this);
        }

        public ref object?[] this[int i] => ref CheckedArrayRef(i);
        public ref object? GetColumn(int row, string column) =>
            ref CheckedArrayRef(row)[ColumnNames.IndexOf(column)];
        public DataSetRow GetRow(int rowIndex) => new DataSetRow(rowIndex, this);
    }

    public class DataSetRow
    {
        //private ref object[] _data;
        private DataSet DataSet;
        private readonly int RowIndex;

        internal DataSetRow(int rowIndex, DataSet dataSet)
        {
            DataSet =  dataSet;
            RowIndex = rowIndex;
        }
        //protected internal Row(int rowIndex, in TFMDataSet dataSet, int columnCount)
        //{
        //    RowIndex = rowIndex;
        //    DataSet = dataSet;
        //    var columns = new Column[columnCount];
        //    for (int i = 0; i < columnCount; i++)
        //        columns[i] = new Column(i, this);
        //    Columns = columns;
        //}
        //protected internal void AddToArray(Row[] rowArray, int rowIndex)
        //{
        //    RowIndex = rowIndex;
        //    rowArray[rowIndex] = this;
        //}
        public DataSetValue[] Values
        {
            get
            {
                var values = new DataSetValue[DataSet.ColumnCount];
                for (int i = 0; i < DataSet.ColumnCount; i++)
                    values[i] = new DataSetValue(RowIndex, i, DataSet);
                return values;
            }
        }

        public DataSetValue this[int i] => new DataSetValue(RowIndex, i, DataSet);
        //public ref object? this[string columnName] => ref DataSet.GetColumn(RowIndex, columnName);

        public override string ToString()
        {
            return $"{DataSet.Name} - Row {RowIndex}";
        }
    }

    public class DataSetValue
    {
        private readonly int RowIndex;
        private readonly int ColumnIndex;
        private DataSet DataSet;

        public ref object? Value => ref DataSet[RowIndex][ColumnIndex];
        public ref string ColumnName => ref DataSet.ColumnNames[ColumnIndex];

        internal DataSetValue(int rowIndex, int columnIndex,DataSet dataSet)
        {
            RowIndex = rowIndex;
            ColumnIndex = columnIndex;
            DataSet = dataSet;
        }

        public override string ToString()
        {
            return $"({ColumnName}){Value ?? "null"}";
        }

    }
}
