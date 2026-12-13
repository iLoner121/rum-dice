namespace RumDice.Framework;

public interface IModuleActivator {
    object Resolve(IServiceProvider scopedProvider, Type serviceType);
}
