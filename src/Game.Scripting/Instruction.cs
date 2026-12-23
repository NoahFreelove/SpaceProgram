namespace Game.Scripting;

/// <summary>What the machine can do. R is a register of the running function, K a constant of it.</summary>
internal enum Op : byte
{
    Move,          // R[A] = R[B]
    Constant,      // R[A] = K[C]
    Nil,           // R[A] .. R[A+B-1] = nil
    True, False,   // R[A] = true, false
    NewCell,       // R[A] = a cell with R[A] in it: a variable that an inner function uses too
    GetCell,       // R[A] = the value in the cell R[B]
    SetCell,       // the value in the cell R[A] = R[B]
    GetOuter,      // R[A] = outer variable B
    SetOuter,      // outer variable B = R[A]
    GetGlobal,     // R[A] = globals[K[C]]
    // The same two, followed by R[A] = R[A][K[C]], which the short way does in one go:
    GetOuterFor,   // R[A] = outer variable B
    GetGlobalFor,  // R[A] = globals[K[B]]
    SetGlobal,     // globals[K[C]] = R[A]
    GetField,      // R[A] = R[B][K[C]]
    GetIndex,      // R[A] = R[B][R[C]]
    SetField,      // R[A][K[C]] = R[B]
    SetIndex,      // R[A][R[B]] = R[C]
    Method,        // R[A+1] = R[B]; R[A] = R[B][K[C]]
    Add, Subtract, Multiply, Divide, FloorDivide, Modulo, Power, BitAnd, BitOr, BitXor, ShiftLeft, ShiftRight,       // R[A] = R[B] op R[C]
    AddK, SubtractK, MultiplyK, DivideK, FloorDivideK, ModuloK, PowerK,                                              // R[A] = R[B] op K[C]
    Negate, BitNot, Not, Length,   // R[A] = op R[B]
    Concat,        // R[A] = R[B] .. R[B+1] .. and so on, C values
    Jump,          // go to C
    JumpTrue, JumpFalse,           // go to C if R[A] counts as true, as false
    JumpEqual, JumpNotEqual, JumpLess, JumpNotLess, JumpLessOrSame, JumpNotLessOrSame,        // go to C if R[A] op R[B]
    JumpEqualK, JumpNotEqualK, JumpLessK, JumpNotLessK, JumpLessOrSameK, JumpNotLessOrSameK,  // go to C if R[A] op K[B]
    JumpMoreK, JumpNotMoreK, JumpMoreOrSameK, JumpNotMoreOrSameK,
    Call,          // R[A], ... = R[A](R[A+1], ...): B-1 arguments or, for 0, up to Top; C-1 results or, for 0, all
    TailCall,      // return R[A](R[A+1], ...), if that is a function in Lua; otherwise a call, and the Return behind it hands on what it gave
    Return,        // return R[A], ...: B-1 values or, for 0, up to Top
    ReturnNone, ReturnOne,
    ForPrepare,    // R[A] first, R[A+1] last, R[A+2] step; goes to C if there is nothing to do
    ForLoop,       // next number into R[A+3] and back to C, or on
    ForCall,       // R[A+3], ... B values = R[A](R[A+1], R[A+2])
    ForNext,       // if R[A+3] is not nil: R[A+2] = R[A+3], go to C
    NewTable,      // R[A] = {}, with room for B items and C fields
    SetList,       // R[A][C], R[A][C+1], ... = R[A+1], ...: B-1 values or, for 0, up to Top
    Closure,       // R[A] = the inner function C
    VarArg         // R[A], ... = ...: B-1 values or, for 0, all
}

/// <remarks>All in one number, because the processor can then keep it in one register.</remarks>
internal readonly struct Instruction(Op op, int a = 0, int b = 0, int c = 0)
{
    private readonly ulong _all = (ulong)(byte)op | (ulong)(byte)a << 8 | (ulong)(ushort)b << 16 | (ulong)(uint)c << 32;
    internal Op Op => (Op)(byte)_all;
    internal int A => (byte)(_all >> 8);
    internal int B => (ushort)(_all >> 16);
    internal int C => (int)(_all >> 32);
    public override string ToString() => $"{Op} {A} {B} {C}";
}

/// <summary>The metamethods, in the order of <see cref="MetaNames.All"/>. At most 32.</summary>
internal enum Meta
{
    Index, NewIndex, Call, Add, Subtract, Multiply, Divide, FloorDivide, Modulo, Power, BitAnd, BitOr, BitXor, ShiftLeft, ShiftRight,
    Negate, BitNot, Length, Concat, Equal, Less, LessOrSame, ToText, Name, Pairs, Guard
}

internal static class MetaNames
{
    internal static readonly ScriptString[] All = System.Array.ConvertAll(new[] { "__index", "__newindex", "__call", "__add", "__sub", "__mul", "__div",
        "__idiv", "__mod", "__pow", "__band", "__bor", "__bxor", "__shl", "__shr", "__unm", "__bnot", "__len", "__concat", "__eq", "__lt", "__le",
        "__tostring", "__name", "__pairs", "__metatable" }, ScriptString.Constant);
    internal static Meta Of(Op op) => op <= Op.ShiftRight ? Meta.Add + (op - Op.Add) : Meta.Add + (op - Op.AddK);
}
