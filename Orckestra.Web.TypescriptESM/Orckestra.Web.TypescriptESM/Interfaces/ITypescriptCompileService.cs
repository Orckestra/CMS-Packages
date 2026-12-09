namespace Orckestra.Web.TypescriptESM.Interfaces
{
    public interface ITypescriptCompileService
    {
        bool InvokeService();
        bool ConfigureService(string taskName, string baseDirPath, int compilerTimeOutSeconds, string pathConfigFile, string pathBundleFile, string pathEntryFile, bool allowOverwrite, bool useMinification, string minifiedName);
        bool IsSourceChanged();
        void SetSourceChanged();
        void SetSourceLast();
    }
}