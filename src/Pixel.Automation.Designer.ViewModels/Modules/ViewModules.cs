using Caliburn.Micro;
using Ninject.Modules;
using Ninject;
using Notifications.Wpf.Core;
using Pixel.Automation.AppExplorer.ViewModels.ControlEditor;
using Pixel.Automation.Designer.ViewModels.AutomationBuilder;
using Pixel.Automation.Designer.ViewModels.DragDropHandlers;
using Pixel.Automation.Designer.ViewModels.Factory;
using Pixel.Automation.Designer.ViewModels.Mcp;
using Pixel.Automation.Projects;
using Pixel.Automation.Editor.Core.Helpers;
using Pixel.Automation.Editor.Core.Interfaces;
using Pixel.Automation.HttpRequest.Editor;
using IDropTarget = GongSolutions.Wpf.DragDrop.IDropTarget;

namespace Pixel.Automation.Designer.ViewModels.Modules
{
    public class ViewModules : NinjectModule
    {
        public override void Load()
        {
            Kernel.Bind<IEventAggregator>().To<EventAggregator>().InSingletonScope();
            Kernel.Bind<IWindowManager>().To<WindowManager>().InSingletonScope();
            Kernel.Bind<INotificationManager>().To<NotificationManager>().InSingletonScope();
            Kernel.Bind<IPlatformProvider>().To<XamlPlatformProvider>().InSingletonScope();

            Kernel.Bind<IShell>().To<DesignerWindowViewModel>();
            Kernel.Bind<DesignerAutomationProjectSessionRegistry>().ToSelf().InSingletonScope();
            Kernel.Bind<IAutomationProjectSessionLookup>().ToMethod(ctx => ctx.Kernel.Get<DesignerAutomationProjectSessionRegistry>()).InSingletonScope();
            Kernel.Bind<IAutomationProjectSessionRegistration>().ToMethod(ctx => ctx.Kernel.Get<DesignerAutomationProjectSessionRegistry>()).InSingletonScope();
            Kernel.Bind<AutomationProjectWriteCoordinator>().ToSelf().InSingletonScope();
            Kernel.Bind<IAutomationProjectWriteCoordinator>().ToMethod(ctx => ctx.Kernel.Get<AutomationProjectWriteCoordinator>()).InSingletonScope();
            Kernel.Bind<IAutomationProjectCreationService>().To<AutomationProjectCreationService>().InSingletonScope();
            Kernel.Bind<IAutomationControlVersionCatalog>().To<DesignerAutomationControlVersionCatalog>().InSingletonScope();
            Kernel.Bind<IAutomationProjectReferenceService>().To<AutomationProjectReferenceService>().InSingletonScope();
            Kernel.Bind<IAutomationProjectFixtureService>().To<AutomationProjectFixtureService>().InSingletonScope();
            Kernel.Bind<IAutomationProjectTestCaseService>().To<AutomationProjectTestCaseService>().InSingletonScope();
            Kernel.Bind<IAutomationProjectDataModelService>().To<AutomationProjectDataModelService>().InSingletonScope();
            Kernel.Bind<IAutomationProjectPublishService>().To<AutomationProjectPublishService>().InSingletonScope();
            Kernel.Bind<IAutomationProjectDataSourceService>().To<AutomationProjectDataSourceService>().InSingletonScope();
            Kernel.Bind<IAutomationProjectManagementService>().To<DesignerAutomationProjectManagementService>().InSingletonScope();
          
            Kernel.Bind<IHome>().To<HomeViewModel>().InSingletonScope();
            Kernel.Bind<INewProject>().To<NewProjectViewModel>();
            Kernel.Bind<IEditorFactory>().To<EditorFactory>();        
          
            Kernel.Bind<IControlEditorFactory>().To<ControlEditorFactory>();
           
            //Kernel.Bind<IPrefabBuilder>().To<PrefabBuilderViewModel>();
            //Kernel.Bind<IPrefabBuilderFactory>().ToFactory();

            Kernel.Bind<IArgumentExtractor>().To<ArgumentExtractor>().InSingletonScope();
            Kernel.Bind<IScriptExtactor>().To<ScriptExtractor>().InSingletonScope();

            Kernel.Bind<IDropTarget>().To<ComponentDropHandler>().InTransientScope();

            Kernel.Bind<IVersionManagerFactory>().To<VersionManagerFactory>();

            Kernel.Bind<IHttpRequestEditor>().To<HttpRequestConfigurationViewModel>();
        }
    }
}
