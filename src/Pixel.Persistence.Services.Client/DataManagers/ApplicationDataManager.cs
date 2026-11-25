using Dawn;
using Pixel.Automation.Core;
using Pixel.Automation.Core.Controls;
using Pixel.Automation.Core.Interfaces;
using Pixel.Automation.Core.Models;
using Serilog;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Pixel.Persistence.Services.Client
{
    public class ApplicationDataManager : IApplicationDataManager
    {
        private readonly ILogger logger = Log.ForContext<ApplicationDataManager>();

        private readonly IApplicationRepositoryClient appRepositoryClient;
        private readonly IControlRepositoryClient controlRepositoryClient;              
        private readonly ISerializer serializer;
        private readonly ITypeProvider typeProvider;
        private readonly ApplicationSettings applicationSettings;
        private readonly IApplicationFileSystem applicationFileSystem;
        private readonly IApplicationWriteCoordinator writeCoordinator;
        private readonly DateTime lastUpdated;

        bool IsOnlineMode
        {
            get => !this.applicationSettings.IsOfflineMode;
        }

        #region Constructor

        public ApplicationDataManager(ISerializer serializer, ITypeProvider typeProvider, IApplicationRepositoryClient appRepositoryClient,
            IControlRepositoryClient controlRepositoryClient, ApplicationSettings applicationSettings, IApplicationFileSystem applicationFileSystem,
            IApplicationWriteCoordinator writeCoordinator)
        {
            this.serializer = Guard.Argument(serializer).NotNull().Value;
            this.typeProvider = Guard.Argument(typeProvider).NotNull().Value;            
            this.appRepositoryClient = Guard.Argument(appRepositoryClient).NotNull().Value;
            this.controlRepositoryClient = Guard.Argument(controlRepositoryClient).NotNull().Value;            
            this.applicationSettings = Guard.Argument(applicationSettings).NotNull();
            this.applicationFileSystem = Guard.Argument(applicationFileSystem).NotNull().Value;            
            this.writeCoordinator = Guard.Argument(writeCoordinator).NotNull().Value;
            
            CreateLocalDataDirectories();

            if(IsOnlineMode)
            {
                string lastUpdatedDataFile = Path.Combine(applicationSettings.ApplicationDirectory, Constants.LastUpdatedFileName);
                if (File.Exists(lastUpdatedDataFile))
                {
                    if (!DateTime.TryParse(File.ReadAllText(lastUpdatedDataFile), out lastUpdated))
                    {
                        throw new Exception($"Failed to read last updated data from file : {lastUpdatedDataFile}");
                    }
                    File.Delete(lastUpdatedDataFile);
                }
                else
                {
                    lastUpdated = DateTime.MinValue.ToUniversalTime();
                }
                File.WriteAllText(lastUpdatedDataFile, DateTime.Now.ToUniversalTime().ToString("O"));
            }            
        }

        void CreateLocalDataDirectories()
        {
            if (!Directory.Exists(applicationSettings.ApplicationDirectory))
            {
                Directory.CreateDirectory(applicationSettings.ApplicationDirectory);
            }
            if (!Directory.Exists(applicationSettings.AutomationDirectory))
            {
                Directory.CreateDirectory(applicationSettings.AutomationDirectory);
            }           
        }

        public void CleanLocalData()
        {
            if (Directory.Exists(applicationSettings.ApplicationDirectory))
            {
                Directory.Delete(applicationSettings.ApplicationDirectory, true);
                logger.Information($"Delted local application data directory {applicationSettings.ApplicationDirectory}.");
            }
            if (Directory.Exists(applicationSettings.AutomationDirectory))
            {
                Directory.Delete(applicationSettings.AutomationDirectory, true);
                logger.Information($"Delte local automation data directory {applicationSettings.AutomationDirectory}.");
            }           
            CreateLocalDataDirectories();
        }

        #endregion Constructor

        #region Applications 

        /// <inheritdoc/>    
        public IEnumerable<ApplicationDescription> GetAllApplications()
        {
            foreach (var app in Directory.GetDirectories(this.applicationSettings.ApplicationDirectory))
            {
                string appFile = Directory.GetFiles(app, "*.app", SearchOption.TopDirectoryOnly).FirstOrDefault();
                if (appFile == null)
                    continue;

                ApplicationDescription application = serializer.Deserialize<ApplicationDescription>(appFile);
                yield return application;
            }
            yield break;
        }

#nullable enable
        /// <inheritdoc/>
        public ApplicationDescription? GetSavedApplication(string applicationId)
        {
            string canonicalFile;
            try
            {
                canonicalFile = ResolveSavedApplicationFile(applicationId);
            }
            catch (ArgumentException)
            {
                return null;
            }

            FileAttributes? canonicalAttributes = null;
            try
            {
                canonicalAttributes = File.GetAttributes(canonicalFile);
            }
            catch (FileNotFoundException)
            {
            }
            catch (DirectoryNotFoundException)
            {
            }

            if (canonicalAttributes.HasValue)
                return ReadSavedApplicationFile(canonicalFile, applicationId, canonicalAttributes.Value);

            var applicationDirectory = Path.GetDirectoryName(canonicalFile)!;
            string[] applicationFiles;
            try
            {
                applicationFiles = Directory.GetFiles(applicationDirectory, "*.app", SearchOption.TopDirectoryOnly);
            }
            catch (DirectoryNotFoundException)
            {
                return null;
            }

            if (applicationFiles.Length == 0) return null;
            if (applicationFiles.Length > 1)
                throw new InvalidDataException($"Application directory '{applicationDirectory}' contains multiple legacy application files.");
            var applicationFile = applicationFiles[0];
            var attributes = File.GetAttributes(applicationFile);
            return ReadSavedApplicationFile(applicationFile, applicationId, attributes);
        }

        private ApplicationDescription ReadSavedApplicationFile(string applicationFile, string applicationId, FileAttributes attributes)
        {
            if ((attributes & FileAttributes.Directory) != 0)
                throw new InvalidDataException($"Application path '{applicationFile}' is a directory, not an application file.");
            if (new FileInfo(applicationFile).Length == 0)
                throw new InvalidDataException($"Application file '{applicationFile}' is empty.");

            var application = serializer.Deserialize<ApplicationDescription>(applicationFile, typeProvider.GetKnownTypes());
            if (application == null || application.ApplicationId != applicationId)
                throw new InvalidDataException($"Application file '{applicationFile}' did not contain the requested ID.");
            return application;
        }
#nullable disable

        /// <inheritdoc/>     
        public async Task AddApplicationAsync(ApplicationDescription applicationDescription)
        {
            await writeCoordinator.ExecuteAsync(applicationDescription.ApplicationId, async () =>
            {
                if (IsOnlineMode)
                    await this.appRepositoryClient.AddApplication(applicationDescription);

                Directory.CreateDirectory(Path.Combine(applicationSettings.ApplicationDirectory, applicationDescription.ApplicationId));
                Directory.CreateDirectory(Path.Combine(applicationSettings.ApplicationDirectory, applicationDescription.ApplicationId, Constants.ControlsDirectory));
                SaveApplicationToDisk(applicationDescription);
            }).ConfigureAwait(false);
        }

        /// <inheritdoc/>
#nullable enable
        public async Task<ApplicationDescription?> GetApplicationForReconciliationAsync(string applicationId)
        {
            return await writeCoordinator.ExecuteAsync(applicationId, () =>
                GetApplicationForReconciliationCoreAsync(applicationId)).ConfigureAwait(false);
        }

        private async Task<ApplicationDescription?> GetApplicationForReconciliationCoreAsync(string applicationId)
        {
            if (string.IsNullOrWhiteSpace(applicationId) || Path.GetFileName(applicationId) != applicationId)
                throw new ArgumentException("Application ID must be a single path-safe identifier.", nameof(applicationId));

            var applicationFile = ResolveSavedApplicationFile(applicationId);

            // The serializer and file checks are synchronous; keep them off callers such as the WPF dispatcher.
            var (localApplication, localReadFailure) = await Task.Run(() =>
            {
                ApplicationDescription? candidate = null;
                Exception? failure = null;
                try
                {
                    var attributes = File.GetAttributes(applicationFile);
                    if ((attributes & FileAttributes.Directory) != 0)
                        throw new InvalidDataException($"Application path '{applicationFile}' is a directory, not an application file.");
                    if (new FileInfo(applicationFile).Length == 0)
                        throw new InvalidDataException($"Application file '{applicationFile}' is empty.");

                    var deserialized = serializer.Deserialize<ApplicationDescription>(applicationFile, typeProvider.GetKnownTypes());
                    if (deserialized == null || deserialized.ApplicationId != applicationId)
                        throw new InvalidDataException($"Application file '{applicationFile}' did not contain the requested ID.");

                    // Do not make a mismatched local record eligible for the successful-return path.
                    candidate = deserialized;
                }
                catch (FileNotFoundException) { }
                catch (DirectoryNotFoundException) { }
                catch (Exception exception)
                {
                    failure = exception;
                    logger.Warning(exception, "Could not read local application {ApplicationId} during reconciliation.", applicationId);
                }

                return (candidate, failure);
            }).ConfigureAwait(false);

            if (localApplication != null)
                return localApplication;

            if (!IsOnlineMode)
            {
                if (localReadFailure != null)
                    throw new InvalidDataException($"Local application '{applicationId}' could not be reconciled while offline.", localReadFailure);
                return null;
            }

            // A remote create may have succeeded before the local write failed. Query only this ID;
            // an unrelated malformed local application must not block recovery.
            var remoteApplication = await appRepositoryClient.GetApplication(applicationId);
            if (remoteApplication == null)
                return null;
            if (remoteApplication.ApplicationId != applicationId)
                throw new InvalidDataException($"Remote lookup for '{applicationId}' returned application '{remoteApplication.ApplicationId}'.");

            try
            {
                SaveApplicationToDisk(remoteApplication);
            }
            catch (Exception repairException)
            {
                // Remote lookup established the saved result even if repairing the local cache fails.
                logger.Warning(repairException, "Could not repair local application {ApplicationId} after reconciliation.", applicationId);
            }
            return remoteApplication;
        }
#nullable disable

        /// <inheritdoc/>     
        public async Task UpdateApplicationAsync(ApplicationDescription applicationDescription)
        {
            await writeCoordinator.ExecuteAsync(applicationDescription.ApplicationId, async () =>
            {
                if (IsOnlineMode)
                    await this.appRepositoryClient.UpdateApplication(applicationDescription);
                SaveApplicationToDisk(applicationDescription);
            }).ConfigureAwait(false);
        }

        /// <inheritdoc/>     
        public async Task DeleteApplicationAsync(ApplicationDescription applicationDescription)
        {
            await writeCoordinator.ExecuteAsync(applicationDescription.ApplicationId, async () =>
            {
                var current = ReadSavedApplication(applicationDescription.ApplicationId);
                if (IsOnlineMode)
                    await this.appRepositoryClient.DeleteApplicationAsync(current);
                current.IsDeleted = true;
                applicationDescription.IsDeleted = true;
                SaveApplicationToDisk(current);
            }).ConfigureAwait(false);
            logger.Information("Application : '{0}; was deleted", applicationDescription.ApplicationName);
        }

        /// <inheritdoc/>     
        public async Task AddApplicationScreen(ApplicationDescription applicationDescription, ApplicationScreen applicationScreen)
        {
            await writeCoordinator.ExecuteAsync(applicationDescription.ApplicationId, async () =>
            {
                var current = ReadSavedApplication(applicationDescription.ApplicationId);
                if (IsOnlineMode)
                    await this.appRepositoryClient.AddApplicationScreen(applicationDescription.ApplicationId, applicationScreen);
                if (current.Screens.All(screen => screen.ScreenId != applicationScreen.ScreenId))
                    current.Screens.Add(applicationScreen);
                SaveApplicationToDisk(current);
            }).ConfigureAwait(false);
        }

        /// <inheritdoc/>
        public Task<ApplicationScreenSaveReconciliation> ReconcileApplicationScreenAddAsync(string applicationId, string screenId)
        {
            return writeCoordinator.ExecuteAsync(applicationId, async () =>
            {
                if (IsOnlineMode)
                {
                    ApplicationDescription? remoteApplication;
                    try
                    {
                        // Always ask the authority. A stale local file cannot prove a remote add failed.
                        remoteApplication = await appRepositoryClient.GetApplication(applicationId).ConfigureAwait(false);
                    }
                    catch (Exception exception)
                    {
                        logger.Warning(exception, "Could not verify screen {ScreenId} on application {ApplicationId} after an uncertain save.",
                            screenId, applicationId);
                        return new ApplicationScreenSaveReconciliation(ApplicationScreenSaveOutcome.Unknown, false,
                            "The repository could not confirm whether the screen was saved.");
                    }

                    if (remoteApplication == null || remoteApplication.ApplicationId != applicationId)
                    {
                        logger.Warning("Repository lookup for application {ApplicationId} could not establish screen {ScreenId} state.",
                            applicationId, screenId);
                        return new ApplicationScreenSaveReconciliation(ApplicationScreenSaveOutcome.Unknown, false,
                            "The repository did not return the requested application, so the screen save outcome is unknown.");
                    }

                    var screenWasSaved = remoteApplication.Screens.Any(screen => screen.ScreenId == screenId);
                    try
                    {
                        SaveApplicationToDisk(remoteApplication);
                        return new ApplicationScreenSaveReconciliation(screenWasSaved
                            ? ApplicationScreenSaveOutcome.ConfirmedSaved
                            : ApplicationScreenSaveOutcome.ConfirmedAbsent, true);
                    }
                    catch (Exception exception)
                    {
                        logger.Warning(exception, "Could not repair local application {ApplicationId} after screen save reconciliation.",
                            applicationId);
                        return new ApplicationScreenSaveReconciliation(screenWasSaved
                            ? ApplicationScreenSaveOutcome.ConfirmedSaved
                            : ApplicationScreenSaveOutcome.ConfirmedAbsent, false,
                            "The repository established the screen outcome, but the local application copy could not be repaired.");
                    }
                }

                try
                {
                    var localApplication = await GetApplicationForReconciliationAsync(applicationId).ConfigureAwait(false);
                    if (localApplication == null || localApplication.IsDeleted)
                        return new ApplicationScreenSaveReconciliation(ApplicationScreenSaveOutcome.Unknown, false,
                            "The local application could not establish the screen save outcome.");

                    return new ApplicationScreenSaveReconciliation(localApplication.Screens.Any(screen => screen.ScreenId == screenId)
                        ? ApplicationScreenSaveOutcome.ConfirmedSaved
                        : ApplicationScreenSaveOutcome.ConfirmedAbsent, true);
                }
                catch (Exception exception)
                {
                    logger.Warning(exception, "Could not verify local screen {ScreenId} on application {ApplicationId} after an uncertain save.",
                        screenId, applicationId);
                    return new ApplicationScreenSaveReconciliation(ApplicationScreenSaveOutcome.Unknown, false,
                        "The local application could not confirm whether the screen was saved.");
                }
            });
        }

        /// <inheritdoc/>
        public Task<ApplicationControlRegistrationReconciliation> ReconcileControlRegistrationAsync(
            ApplicationDescription application, ControlDescription controlDescription, string screenId)
        {
            ArgumentNullException.ThrowIfNull(application);
            ArgumentNullException.ThrowIfNull(controlDescription);
            return writeCoordinator.ExecuteAsync(application.ApplicationId, async () =>
            {
                if (IsOnlineMode)
                {
                    ApplicationDescription remoteApplication;
                    IEnumerable<ControlDescription> remoteControls;
                    try
                    {
                        remoteApplication = await appRepositoryClient.GetApplication(application.ApplicationId).ConfigureAwait(false);
                        if (remoteApplication == null || remoteApplication.ApplicationId != application.ApplicationId)
                            return new ApplicationControlRegistrationReconciliation(ApplicationControlRegistrationOutcome.Unknown,
                                false, "The repository did not return the requested application.");

                        remoteControls = await controlRepositoryClient.GetControls(application.ApplicationId, DateTime.MinValue)
                            .ConfigureAwait(false);
                    }
                    catch (Exception exception)
                    {
                        logger.Warning(exception, "Could not verify control {ControlId} version {Version} on application {ApplicationId}.",
                            controlDescription.ControlId, controlDescription.Version, application.ApplicationId);
                        return new ApplicationControlRegistrationReconciliation(ApplicationControlRegistrationOutcome.Unknown,
                            false, "The repository could not confirm whether the control was registered.");
                    }

                    var remoteScreen = remoteApplication.Screens.SingleOrDefault(screen => screen.ScreenId == screenId);
                    var hasMembership = remoteScreen?.AvailableControls.Contains(controlDescription.ControlId) == true;
                    var remoteControl = remoteControls.SingleOrDefault(saved => saved.ControlId == controlDescription.ControlId &&
                        saved.Version.Equals(controlDescription.Version));
                    if (!hasMembership && remoteControl == null)
                        return new ApplicationControlRegistrationReconciliation(ApplicationControlRegistrationOutcome.ConfirmedAbsent,
                            false, "The repository confirmed that neither the control revision nor its screen membership was saved.");
                    if (!hasMembership || remoteControl == null)
                        return new ApplicationControlRegistrationReconciliation(ApplicationControlRegistrationOutcome.Unknown,
                            false, "The repository has only part of the control registration; its complete state is unknown.");

                    try
                    {
                        SaveControlToDisk(remoteControl);
                        SaveApplicationToDisk(remoteApplication);
                        return new ApplicationControlRegistrationReconciliation(ApplicationControlRegistrationOutcome.ConfirmedSaved, true);
                    }
                    catch (Exception exception)
                    {
                        logger.Warning(exception, "Could not repair local control {ControlId} after confirming its repository save.",
                            controlDescription.ControlId);
                        return new ApplicationControlRegistrationReconciliation(ApplicationControlRegistrationOutcome.ConfirmedSaved,
                            false, "The repository confirmed the control save, but the local copy could not be repaired.");
                    }
                }

                var controlFile = GetControlFile(controlDescription);
                if (!File.Exists(controlFile))
                    return new ApplicationControlRegistrationReconciliation(ApplicationControlRegistrationOutcome.ConfirmedAbsent,
                        false, "No local control revision was saved for the assigned ID.");

                ControlDescription savedControl;
                try
                {
                    savedControl = serializer.Deserialize<ControlDescription>(controlFile);
                }
                catch (Exception exception)
                {
                    logger.Warning(exception, "Could not read local control {ControlId} while reconciling its membership.",
                        controlDescription.ControlId);
                    return new ApplicationControlRegistrationReconciliation(ApplicationControlRegistrationOutcome.Unknown,
                        false, "The local control revision exists but could not be read.");
                }

                if (savedControl.ControlId != controlDescription.ControlId || savedControl.ApplicationId != application.ApplicationId ||
                    !savedControl.Version.Equals(controlDescription.Version))
                    return new ApplicationControlRegistrationReconciliation(ApplicationControlRegistrationOutcome.Unknown,
                        false, "The local control file does not match the assigned control ID and revision.");

                try
                {
                    var localScreen = application.Screens.SingleOrDefault(screen => screen.ScreenId == screenId);
                    if (localScreen == null)
                        return new ApplicationControlRegistrationReconciliation(ApplicationControlRegistrationOutcome.Unknown,
                            false, "The previously validated screen is no longer available for local repair.");
                    if (!localScreen.AvailableControls.Contains(controlDescription.ControlId))
                        localScreen.AvailableControls.Add(controlDescription.ControlId);
                    SaveApplicationToDisk(application);
                    return new ApplicationControlRegistrationReconciliation(ApplicationControlRegistrationOutcome.ConfirmedSaved, true);
                }
                catch (Exception exception)
                {
                    logger.Warning(exception, "Could not repair local application {ApplicationId} membership for control {ControlId}.",
                        application.ApplicationId, controlDescription.ControlId);
                    return new ApplicationControlRegistrationReconciliation(ApplicationControlRegistrationOutcome.Unknown,
                        false, "The local control was saved, but its screen membership could not be repaired.");
                }
            });
        }

        /// <inheritdoc/>     
        public async Task RenameApplicationScreen(ApplicationDescription applicationDescription, ApplicationScreen screen, string newName)
        {
            await writeCoordinator.ExecuteAsync(applicationDescription.ApplicationId, async () =>
            {
                var current = ReadSavedApplication(applicationDescription.ApplicationId);
                var currentScreen = current.Screens.Single(saved => saved.ScreenId == screen.ScreenId);
                if (IsOnlineMode)
                    await this.appRepositoryClient.RenameApplicationScreen(applicationDescription.ApplicationId, screen.ScreenId, newName);
                currentScreen.ScreenName = newName;
                SaveApplicationToDisk(current);
            }).ConfigureAwait(false);
        }

        public async Task DownloadApplicationsWithControlsAsync()
        {
            await DownloadApplicationsAsync();
            var applications = GetAllApplications();
            foreach(var application in applications)
            {
                await DownloadControlsAsync(application.ApplicationId);
            }
        }

        public async Task DownloadApplicationsAsync()
        {
            if(IsOnlineMode)
            {
                var applications = await this.appRepositoryClient.GetApplications(this.lastUpdated);
                foreach (var application in applications)
                {
                    SaveApplicationToDisk(application);
                    logger.Information("Downloaded Application : {applicationName}", application.ApplicationName);
                }
            }            
        }

        public async Task DownloadControlsAsync(string applicationId)
        {
            if(IsOnlineMode)
            {
                var controls = await this.controlRepositoryClient.GetControls(applicationId, this.lastUpdated);
                foreach (var control in controls)
                {
                    SaveControlToDisk(control);
                    logger.Information("Downloaded control : {0} for application : {1}", control.ControlName, control.ApplicationId);
                }

                var controlImages = await this.controlRepositoryClient.GetControlImages(applicationId, this.lastUpdated);
                foreach (var image in controlImages)
                {
                    string imageFile = Path.Combine(applicationSettings.ApplicationDirectory, applicationId, Constants.ControlsDirectory, image.ControlId,
                        image.Version, image.FileName);
                    if(File.Exists(imageFile))
                    {
                        File.Delete(imageFile);
                    }
                    using(MemoryStream ms = new MemoryStream(image.Bytes))
                    {
                        using(FileStream fs = new FileStream(imageFile, FileMode.CreateNew))
                        {
                            ms.Seek(0, SeekOrigin.Begin);
                            ms.CopyTo(fs);
                        }
                    }
                    logger.Information("Downloaded control image : {0} for application : {1}", image.FileName, applicationId);
                }
            }            
        }

        /// <inheritdoc/>    
        public string SaveApplicationToDisk(ApplicationDescription application)
        {
            return writeCoordinator.Execute(application.ApplicationId, () => SaveApplicationCore(application));
        }

        /// <summary>Loads current committed state before applying a local document-only membership change.</summary>
        public Task UpdateApplicationDocumentAsync(string applicationId, Action<ApplicationDescription> applyChange)
        {
            ArgumentNullException.ThrowIfNull(applyChange);
            return writeCoordinator.ExecuteAsync(applicationId, () =>
            {
                var current = ReadSavedApplication(applicationId);
                applyChange(current);
                SaveApplicationToDisk(current);
                return Task.CompletedTask;
            });
        }

        private string SaveApplicationCore(ApplicationDescription application)
        {
            string appDirectory = this.applicationFileSystem.GetApplicationDirectory(application);
            if (!Directory.Exists(appDirectory))
            {
                Directory.CreateDirectory(appDirectory);
            }

            string appFile = this.applicationFileSystem.GetApplicationFile(application);
            SerializeAndPublishDocument(appFile, application, typeProvider.GetKnownTypes());
            return appFile;
        }

        #endregion Applications

        #region Controls

        /// <inheritdoc/>   
        public async Task AddControlToScreenAsync(ControlDescription controlDescription, string screenId)
        {
            await writeCoordinator.ExecuteAsync(controlDescription.ApplicationId, async () =>
            {
                var current = ReadSavedApplication(controlDescription.ApplicationId);
                var screen = current.Screens.Single(item => item.ScreenId == screenId);
                if (IsOnlineMode)
                    await controlRepositoryClient.AddControlToScreen(controlDescription, screenId);
                SaveControlToDisk(controlDescription);
                if (!screen.AvailableControls.Contains(controlDescription.ControlId))
                    screen.AvailableControls.Add(controlDescription.ControlId);
                SaveApplicationToDisk(current);
            }).ConfigureAwait(false);
        }

        /// <inheritdoc/> 
        public async Task MoveControlToScreen(ControlDescription controlDescription, string targetScreenId)
        {
            await writeCoordinator.ExecuteAsync(controlDescription.ApplicationId, async () =>
            {
                var current = ReadSavedApplication(controlDescription.ApplicationId);
                var target = current.Screens.Single(item => item.ScreenId == targetScreenId);
                if (IsOnlineMode)
                    await appRepositoryClient.MoveControlToScreen(controlDescription, targetScreenId);
                foreach (var screen in current.Screens)
                    screen.AvailableControls.RemoveAll(id => id == controlDescription.ControlId);
                target.AvailableControls.Add(controlDescription.ControlId);
                SaveApplicationToDisk(current);
            }).ConfigureAwait(false);
        }

        /// <inheritdoc/> 
        public async Task UpdateControlAsync(ControlDescription controlDescription)
        {            
            if (IsOnlineMode)
            {
                await controlRepositoryClient.UpdateControl(controlDescription);
            }
            SaveControlToDisk(controlDescription);
        }

        /// <inheritdoc/>      
        public async Task DeleteControlAsync(ControlDescription controlDescription)
        {
            await writeCoordinator.ExecuteAsync(controlDescription.ApplicationId, async () =>
            {
                var current = ReadSavedApplication(controlDescription.ApplicationId);
                if (IsOnlineMode)
                    await controlRepositoryClient.DeleteControl(controlDescription);
                controlDescription.IsDeleted = true;
                SaveControlToDisk(controlDescription);
                foreach (var screen in current.Screens)
                    screen.AvailableControls.RemoveAll(id => id == controlDescription.ControlId);
                SaveApplicationToDisk(current);
            }).ConfigureAwait(false);
            logger.Information("Control {0} was deleted", controlDescription.ControlName);
        }

        /// <inheritdoc/>      
        public async Task<string> AddOrUpdateControlImageAsync(ControlDescription controlDescription, Stream stream)
        {
            string controlDirectory = GetControlDirectory(controlDescription);
            Directory.CreateDirectory(controlDirectory);
            //we need a new file name each time we change the image so that application can update image without restart.
            //This is due to caching mechanism of Bitmap which doesn't monitor file content for change but only responds to if file
            //is a different file.
            string saveLocation = Path.Combine(controlDirectory, $"{Path.GetRandomFileName()}.Png");
            using (FileStream fs = new FileStream(saveLocation, FileMode.Create))
            {
                stream.Seek(0, SeekOrigin.Begin);
                stream.CopyTo(fs);
            }
            if(IsOnlineMode)
            {
                await controlRepositoryClient.AddOrUpdateControlImage(controlDescription, saveLocation);
            }
            return saveLocation.Replace("\\", "/");
        }

        /// <inheritdoc/>      
        public async Task DeleteControlImageAsync(ControlDescription controlDescription, string imageFile)
        {
           if(!File.Exists(imageFile))
           {
                throw new FileNotFoundException($"{imageFile} doesn't exist");
           }
           File.Delete(imageFile);
           if (IsOnlineMode)
           {
                await controlRepositoryClient.DeleteControlImageAsync(controlDescription, imageFile);
           }
        }

        /// <inheritdoc/>      
        public IEnumerable<ControlDescription> GetAllControls(ApplicationDescription applicationDescription)
        {
            foreach(var screen in applicationDescription.Screens)
            {
                foreach(var controlId in screen.AvailableControls)
                {
                    string controlDirectory = Path.Combine(applicationSettings.ApplicationDirectory, applicationDescription.ApplicationId, Constants.ControlsDirectory, controlId);
                    foreach(var revision in Directory.EnumerateDirectories(controlDirectory))
                    {
                        string controlPath = Path.Combine(revision, $"{controlId}.dat");
                        if (File.Exists(controlPath))
                        {
                            ControlDescription controlDescription = serializer.Deserialize<ControlDescription>(controlPath);
                            yield return controlDescription;
                        }
                    }                 
                }              
            }
            yield break;
        }

        /// <inheritdoc/>       
        public IEnumerable<ControlDescription> GetControlsForScreen(ApplicationDescription applicationDescription, string screenName)
        {
            if(applicationDescription.Screens.Any(s => s.ScreenName.Equals(screenName)))
            {
                var applicationScreen = applicationDescription.Screens.Single(s => s.ScreenName.Equals(screenName));
                foreach (var controlId in applicationScreen.AvailableControls)
                {
                    string controlDirectory = Path.Combine(applicationSettings.ApplicationDirectory, applicationDescription.ApplicationId, Constants.ControlsDirectory, controlId);
                    var latestRevision = Directory.EnumerateDirectories(controlDirectory).Max(a => a);
                    string controlPath = Path.Combine(latestRevision, $"{controlId}.dat");
                    if (File.Exists(controlPath))
                    {
                        ControlDescription controlDescription = serializer.Deserialize<ControlDescription>(controlPath);
                        yield return controlDescription;
                    }
                }               
            }
            yield break;
        }

       /// <inheritdoc />
       public IEnumerable<ControlDescription> GetAllVersionsOfControl(string applicationId, string controlId)
        {
            string controlDirectory = Path.Combine(applicationSettings.ApplicationDirectory, applicationId, Constants.ControlsDirectory, controlId);
            foreach (var revision in Directory.EnumerateDirectories(controlDirectory))
            {
                string controlPath = Path.Combine(revision, $"{controlId}.dat");
                if (File.Exists(controlPath))
                {
                    ControlDescription controlDescription = serializer.Deserialize<ControlDescription>(controlPath);
                    yield return controlDescription;
                }
            }
        }

        private string SaveControlToDisk(ControlDescription controlDescription)
        {
            Directory.CreateDirectory(GetControlDirectory(controlDescription));
            string fileToCreate = GetControlFile(controlDescription);
            SerializeAndPublishDocument<ControlDescription>(fileToCreate, controlDescription);
            return fileToCreate;
        }

        private void SerializeAndPublishDocument<T>(string destinationFile, T document, List<Type> knownTypes = null)
        {
            var destinationDirectory = Path.GetDirectoryName(destinationFile);
            if (string.IsNullOrEmpty(destinationDirectory))
                throw new ArgumentException("A destination directory is required for a persisted document.", nameof(destinationFile));

            // Keep the temporary file beside the destination so publication stays on the same volume and can be atomic.
            var temporaryFile = Path.Combine(destinationDirectory,
                $"{Path.GetFileName(destinationFile)}.{Guid.NewGuid():N}.tmp");
            try
            {
                serializer.Serialize(temporaryFile, document, knownTypes);
                if (File.Exists(destinationFile))
                    File.Replace(temporaryFile, destinationFile, null);
                else
                    File.Move(temporaryFile, destinationFile);
            }
            finally
            {
                if (File.Exists(temporaryFile))
                    File.Delete(temporaryFile);
            }
        }

        /// <summary>Reads one committed application directly for coordinated read-modify-write operations.</summary>
        private ApplicationDescription ReadSavedApplication(string applicationId)
        {
            var path = Path.Combine(applicationSettings.ApplicationDirectory, applicationId, $"{applicationId}.app");
            if (!File.Exists(path))
                throw new FileNotFoundException($"Saved application '{applicationId}' was not found.", path);
            return serializer.Deserialize<ApplicationDescription>(path, typeProvider.GetKnownTypes());
        }

        private string ResolveSavedApplicationFile(string applicationId)
        {
            if (string.IsNullOrWhiteSpace(applicationId) || Path.GetFileName(applicationId) != applicationId)
                throw new ArgumentException("Application ID must be a single path-safe identifier.", nameof(applicationId));

            var applicationsDirectory = Path.GetFullPath(applicationFileSystem.GetApplicationsDirectory());
            var applicationFile = Path.GetFullPath(Path.Combine(applicationsDirectory, applicationId, $"{applicationId}.app"));
            var expectedPrefix = applicationsDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            if (!applicationFile.StartsWith(expectedPrefix, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Application ID resolves outside the configured inventory.", nameof(applicationId));
            return applicationFile;
        }

        private string GetControlFile(ControlDescription controlItem)
        {
            return Path.Combine(GetControlDirectory(controlItem), $"{controlItem.ControlId}.dat");
        }

        private string GetControlDirectory(ControlDescription controlItem)
        {
            return Path.Combine(applicationSettings.ApplicationDirectory, controlItem.ApplicationId, Constants.ControlsDirectory, controlItem.ControlId, controlItem.Version.ToString());
        }

        #endregion Controls
       
    }
}
