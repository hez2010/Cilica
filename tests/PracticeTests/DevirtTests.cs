namespace Cilica.PracticeTests;

using Cilica.Attributes;
using System.Runtime.CompilerServices;

[Optimize]
public class DelegateRuntimeTests
{
    [Fact]
    public void ClosedDelegateValidatesItsReceiverBeforeLaterEffects()
    {
        int calls = 0;
        Assert.Throws<ArgumentException>(() => BindAndInvoke(null!, ref calls));
        Assert.Equal(0, calls);
        Assert.Equal(42, BindAndInvoke(new Target(), ref calls));
        Assert.Equal(1, calls);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int BindAndInvoke(Target target, ref int calls)
    {
        Func<int> read = target.Read;
        calls++;
        return read();
    }

    sealed class Target
    {
        public int Read() => 42;
    }
}

[Optimize, CheckCodeGenAfterRun]
public class DevirtTests
{
    static Func<int,int> s_Alternative = x => x + 100;
    static int Negate(int x) => -x;

    [Theory]
    [InlineData(true, 105)]
    [InlineData(false, -5)]
    public void DelegatePhiKeepsEachTarget(bool choose, int expected)
    {
        Func<int,int> fn = choose ? s_Alternative : new Func<int,int>(Negate);
        Assert.Equal(expected, fn(5));
        // CHECK: CIL::NullCheck
        // CHECK: call Func`2[int, int]::Invoke
    }

    [Fact]
    public void Delegate_CallVirt()
    {
        var vfn = new Func<int>(new Deriv1().Foo);
        Assert.Equal(150, vfn.Invoke());

        var dfn = new Deriv1().GetBaseFoo();
        Assert.Equal(100, dfn.Invoke());

        // CHECK-NOT: newobj Func`1
        // CHECK-NOT: ::Foo(
    }

    class Base {
        public virtual int Foo() => 100;
    }
    class Deriv1 : Base {
        public override int Foo() => base.Foo() + 50;

        [Optimize]
        public Func<int> GetBaseFoo() => base.Foo;
    }
}
