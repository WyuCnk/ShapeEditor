namespace ShapeEditor.Core.Collections;

/// <summary>
/// 面向 ulong 的轻量环形队列。
/// 
/// 用途：
/// - 替代 Queue&lt;ulong&gt;
/// - 减少泛型集合额外开销
/// - 提供容量和内存估算能力
/// 
/// 实现：
/// - 内部用 ulong[] 环形缓冲区
/// - 队满时自动扩容为 2 倍
/// - 不线程安全，搜索主流程单线程使用
/// </summary>
public sealed class ULongQueue
{
    private ulong[] _buffer;
    private int _head;
    private int _tail;
    private int _count;

    public int Count => _count;

    public int Capacity => _buffer.Length;

    public ULongQueue(int capacity = 16)
    {
        if (capacity < 4)
            capacity = 4;

        _buffer = new ulong[capacity];
        _head = 0;
        _tail = 0;
        _count = 0;
    }

    public void Enqueue(ulong value)
    {
        if (_count == _buffer.Length)
        {
            Resize(_buffer.Length * 2);
        }

        _buffer[_tail] = value;

        _tail++;
        if (_tail == _buffer.Length)
            _tail = 0;

        _count++;
    }

    public ulong Dequeue()
    {
        if (_count == 0)
            throw new InvalidOperationException("Queue is empty.");

        ulong value = _buffer[_head];

        _head++;
        if (_head == _buffer.Length)
            _head = 0;

        _count--;
        return value;
    }

    /// <summary>
    /// 清空队列。
    /// 
    /// 注意：
    /// 这里会清空整个 buffer。
    /// 当前主要在搜索结束时调用，不是高频热路径。
    /// </summary>
    public void Clear()
    {
        Array.Clear(_buffer);
        _head = 0;
        _tail = 0;
        _count = 0;
    }

    /// <summary>
    /// 粗略估算内部数组占用内存。
    /// 不包含对象头、数组头等 CLR 额外开销。
    /// </summary>
    public long EstimatedMemoryBytes()
    {
        return (long)_buffer.Length * sizeof(ulong);
    }

    private void Resize(int newSize)
    {
        ulong[] newBuffer = new ulong[newSize];

        if (_count > 0)
        {
            if (_head < _tail)
            {
                Array.Copy(_buffer, _head, newBuffer, 0, _count);
            }
            else
            {
                int rightLen = _buffer.Length - _head;

                Array.Copy(_buffer, _head, newBuffer, 0, rightLen);
                Array.Copy(_buffer, 0, newBuffer, rightLen, _tail);
            }
        }

        _buffer = newBuffer;
        _head = 0;
        _tail = _count;
    }
}