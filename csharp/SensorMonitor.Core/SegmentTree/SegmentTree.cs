namespace SensorMonitor.Core.SegmentTrees;


public class SegmentTree
{
    
    private double[] _max = Array.Empty<double>();
    private double[] _min = Array.Empty<double>();
    private double[] _sum = Array.Empty<double>();

    private int _size;  
    public int Count => _size;

    
    public double RootMax { get { EnsureBuilt(); return _max[1]; } }

    
    public double RootMin { get { EnsureBuilt(); return _min[1]; } }

    
    public double RootSum { get { EnsureBuilt(); return _sum[1]; } }

   
    
    public void Build(double[] values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Length == 0)
            throw new ArgumentException("Cannot build a tree from an empty array.", nameof(values));

        _size = values.Length;

        _max = new double[4 * _size];
        _min = new double[4 * _size];
        _sum = new double[4 * _size];

        BuildBox(values, 1, 0, _size - 1);
    }

    
    private void BuildBox(double[] values, int box, int left, int right)
    {
        if (left == right)
        {
           
            _max[box] = values[left];
            _min[box] = values[left];
            _sum[box] = values[left];
            return;
        }

        int mid = (left + right) / 2;
        BuildBox(values, 2 * box, left, mid);          
        BuildBox(values, 2 * box + 1, mid + 1, right); 

        
        _max[box] = Math.Max(_max[2 * box], _max[2 * box + 1]);
        _min[box] = Math.Min(_min[2 * box], _min[2 * box + 1]);
        _sum[box] = _sum[2 * box] + _sum[2 * box + 1];
    }

    
    public void Update(int index, double value)
    {
        EnsureBuilt();
        if (index < 0 || index >= _size)
            throw new ArgumentOutOfRangeException(nameof(index), $"Index {index} is outside 0..{_size - 1}.");

        UpdateBox(1, 0, _size - 1, index, value);
    }

  
    private void UpdateBox(int box, int left, int right, int index, double value)
    {
        if (left == right)
        {
            _max[box] = value;
            _min[box] = value;
            _sum[box] = value;
            return;
        }

        int mid = (left + right) / 2;
        if (index <= mid)
            UpdateBox(2 * box, left, mid, index, value);          
        else
            UpdateBox(2 * box + 1, mid + 1, right, index, value); 

        
        _max[box] = Math.Max(_max[2 * box], _max[2 * box + 1]);
        _min[box] = Math.Min(_min[2 * box], _min[2 * box + 1]);
        _sum[box] = _sum[2 * box] + _sum[2 * box + 1];
    }

    public double QuerySum(int l, int r)
    {
        CheckRange(l, r);
        return QuerySumBox(1, 0, _size - 1, l, r);
    }

    public double QueryMax(int l, int r)
    {
        CheckRange(l, r);
        return QueryMaxBox(1, 0, _size - 1, l, r);
    }

    public double QueryMin(int l, int r)
    {
        CheckRange(l, r);
        return QueryMinBox(1, 0, _size - 1, l, r);
    }

    private void EnsureBuilt()
    {
        if (_size == 0)
            throw new InvalidOperationException("Call Build before using the tree.");
    }

    private void CheckRange(int l, int r)
    {
        EnsureBuilt();
        if (l < 0 || r >= _size || l > r)
            throw new ArgumentOutOfRangeException(nameof(l), $"Range {l}..{r} is invalid for a tree of {_size} values.");
    }

    
    private double QuerySumBox(int box, int left, int right, int ql, int qr)
    {
        if (qr < left || right < ql)
            return 0;                      
        if (ql <= left && right <= qr)
            return _sum[box];               

        int mid = (left + right) / 2;       
        return QuerySumBox(2 * box, left, mid, ql, qr)
             + QuerySumBox(2 * box + 1, mid + 1, right, ql, qr);
    }

    private double QueryMaxBox(int box, int left, int right, int ql, int qr)
    {
        if (qr < left || right < ql)
            return double.NegativeInfinity; 
        if (ql <= left && right <= qr)
            return _max[box];

        int mid = (left + right) / 2;
        return Math.Max(QueryMaxBox(2 * box, left, mid, ql, qr),
                        QueryMaxBox(2 * box + 1, mid + 1, right, ql, qr));
    }

    private double QueryMinBox(int box, int left, int right, int ql, int qr)
    {
        if (qr < left || right < ql)
            return double.PositiveInfinity; 
        if (ql <= left && right <= qr)
            return _min[box];

        int mid = (left + right) / 2;
        return Math.Min(QueryMinBox(2 * box, left, mid, ql, qr),
                        QueryMinBox(2 * box + 1, mid + 1, right, ql, qr));
    }
}