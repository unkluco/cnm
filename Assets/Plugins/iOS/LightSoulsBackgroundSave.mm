#import <UIKit/UIKit.h>

extern "C" {
    /// Xin thêm thời gian chạy nền từ iOS để hoàn tất PUT /me/save khi app xuống nền.
    unsigned long _LSBeginBackgroundSaveTask(const char* taskName) {
        UIApplication* app = [UIApplication sharedApplication];
        if (app == nil) {
            return (unsigned long)UIBackgroundTaskInvalid;
        }

        NSString* name = taskName != nullptr
            ? [NSString stringWithUTF8String:taskName]
            : @"LightSoulsCloudSave";

        __block UIBackgroundTaskIdentifier taskId = UIBackgroundTaskInvalid;
        taskId = [app beginBackgroundTaskWithName:name expirationHandler:^{
            if (taskId != UIBackgroundTaskInvalid) {
                [app endBackgroundTask:taskId];
                taskId = UIBackgroundTaskInvalid;
            }
        }];

        return (unsigned long)taskId;
    }

    /// Giải phóng background task khi quá trình đồng bộ cloud save đã xong.
    void _LSEndBackgroundSaveTask(unsigned long rawTaskId) {
        UIApplication* app = [UIApplication sharedApplication];
        UIBackgroundTaskIdentifier taskId = (UIBackgroundTaskIdentifier)rawTaskId;
        if (app != nil && taskId != UIBackgroundTaskInvalid) {
            [app endBackgroundTask:taskId];
        }
    }
}
