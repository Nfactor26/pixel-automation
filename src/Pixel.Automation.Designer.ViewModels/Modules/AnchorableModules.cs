using Caliburn.Micro;
using Ninject;
using Ninject.Extensions.Conventions;
using Ninject.Modules;
using Pixel.Automation.Applications;
using Pixel.Automation.AppExplorer.ViewModels.Application;
using Pixel.Automation.AppExplorer.ViewModels.Contracts;
using Pixel.Automation.AppExplorer.ViewModels.Control;
using Pixel.Automation.AppExplorer.ViewModels.Prefab;
using Pixel.Automation.Core.Interfaces;
using Pixel.Automation.Editor.Core;
using Pixel.Automation.Editor.Core.Interfaces;
using Pixel.Automation.TestDataExplorer.ViewModels;
using Pixel.Automation.TestExplorer.ViewModels;
using System.Collections.ObjectModel;

namespace Pixel.Automation.Designer.ViewModels.Modules
{
    public class AnchorableModules : NinjectModule
    {
        public override void Load()
        {
            Kernel.Bind<ApplicationTypeRegistry>().ToMethod(ctx => new ApplicationTypeRegistry(ctx.Kernel.Get<ITypeProvider>())).InSingletonScope();
            Kernel.Bind<IApplicationTypeRegistry>().ToMethod(ctx => ctx.Kernel.Get<ApplicationTypeRegistry>()).InSingletonScope();
            Kernel.Bind<ApplicationSchemaService>().ToSelf().InSingletonScope();
            Kernel.Bind<ApplicationCreationService>().ToSelf().InSingletonScope();
            Kernel.Bind<IApplicationCreationService>().ToMethod(ctx => ctx.Kernel.Get<ApplicationCreationService>()).InSingletonScope();
            Kernel.Bind<ApplicationUpdateService>().ToSelf().InSingletonScope();
            Kernel.Bind<IApplicationUpdateService>().ToMethod(ctx => ctx.Kernel.Get<ApplicationUpdateService>()).InSingletonScope();
            Kernel.Bind<ApplicationScreenCreationService>().ToSelf().InSingletonScope();
            Kernel.Bind<IApplicationScreenCreationService>().ToMethod(ctx => ctx.Kernel.Get<ApplicationScreenCreationService>()).InSingletonScope();
            Kernel.Bind<ApplicationControlRegistrationService>().ToSelf().InSingletonScope();
            Kernel.Bind<IApplicationControlRegistrationService>().ToMethod(ctx => ctx.Kernel.Get<ApplicationControlRegistrationService>()).InSingletonScope();
            Kernel.Bind<IApplicationExplorerDispatcher>().To<ApplicationExplorerDispatcher>().InSingletonScope();
            Kernel.Bind<ApplicationRepositoryQueryService>().ToSelf().InSingletonScope();
            Kernel.Bind<IAnchorable>().To<PropertyGridViewModel>().InSingletonScope();
            Kernel.Bind<IAnchorable>().To<ComponentToolBoxViewModel>().InSingletonScope();        
            Kernel.Bind<IAnchorable>().To<TestExplorerHostViewModel>().InSingletonScope();

            Kernel.Bind<ApplicationExplorerViewModel>().ToSelf().InSingletonScope();
            Kernel.Bind<IAnchorable>().ToMethod(ctx => ctx.Kernel.Get<ApplicationExplorerViewModel>()).InSingletonScope();
            Kernel.Bind<IApplicationExplorerUpdater>().ToMethod(ctx => ctx.Kernel.Get<ApplicationExplorerViewModel>()).InSingletonScope();
            Kernel.Bind<IAnchorable>().To<TestDataExplorerHostViewModel>().InSingletonScope();

            //Kernel.Bind(x => x.FromAssembliesInPath(".", a => a.GetAssemblyName()
            //.EndsWith("ViewModels")).SelectAllClasses().InheritedFrom<IToolBox>()
            //.BindAllInterfaces().Configure(s => s.InSingletonScope()));

            Kernel.Bind<IReadOnlyCollection<IAnchorable>>()
            .ToMethod(ctx => new ReadOnlyCollection<IAnchorable>(ctx.Kernel.GetAll<IAnchorable>().ToList())).InSingletonScope();

            Kernel.Bind(x => x.FromAssembliesInPath(".", a => a.GetAssemblyName()
             .EndsWith("ViewModels")).SelectAllClasses().InheritedFrom<IFlyOut>()
             .BindAllInterfaces().Configure(s => s.InSingletonScope()));

          
            //Kernel.Bind<IFlyOut>().To<SettingsViewModel>().InSingletonScope();

            Kernel.Bind<IApplicationAware>().To<ControlExplorerViewModel>().InSingletonScope();
            Kernel.Bind<IApplicationAware>().To<PrefabExplorerViewModel>().InSingletonScope();
        }
    }
}
