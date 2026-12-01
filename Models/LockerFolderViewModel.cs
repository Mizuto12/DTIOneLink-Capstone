namespace DTIOneLink.Models
{
    // One of the current user's own Digital Locker folders (Records/
    // FileBrowser). Personal, not shared — see LockerFolders.UserId.
    public class LockerFolderViewModel
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public int FileCount { get; set; }
        // UTC: the last rename or file in/out; the created date until then.
        public DateTime ModifiedAt { get; set; }
    }

    // FileBrowser's full view model: the attachments the user can see
    // (RecordsController.VisibilityClause, unchanged) plus that same user's
    // own folder list, so the view can render the folder filter strip and
    // the per-card "move to folder" control without a second request.
    public class FileBrowserViewModel
    {
        public List<RecordAttachmentViewModel> Attachments { get; set; } = new();
        public List<LockerFolderViewModel> Folders { get; set; } = new();
        public bool CanUpload { get; set; }
    }
}
