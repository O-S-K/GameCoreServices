#import <Foundation/Foundation.h>
#import <AppTrackingTransparency/AppTrackingTransparency.h>

extern "C" {

// 0 = not asked, 1 = restricted, 2 = denied, 3 = allowed
int GameCoreTracking_Status(void)
{
    if (@available(iOS 14.5, *))
        return (int)[ATTrackingManager trackingAuthorizationStatus];
    return 3; // older systems have no prompt
}

void GameCoreTracking_Request(void)
{
    if (@available(iOS 14.5, *))
    {
        dispatch_async(dispatch_get_main_queue(), ^{
            [ATTrackingManager requestTrackingAuthorizationWithCompletionHandler:^(ATTrackingManagerAuthorizationStatus status) {}];
        });
    }
}

}
