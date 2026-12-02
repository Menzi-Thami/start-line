// Keeps the production API loaded on the free App Service plan, which unloads the app after about 20 idle minutes.
// While it's unloaded nothing runs inside it, so morning reminders went out late or not at all (telemetry on PR #340:
// GitHub ran the 10-minute keep-awake workflow only 1 to 4 times a day). Azure runs this test on time.
//
// It is a URL ping test on purpose: ping tests are free ("Ping web tests: Free" on Azure Monitor pricing) and supported
// until 30 September 2028. A standard test would cost about $0.0008 a run, roughly $7 a month at this frequency.
// One location every 5 minutes is enough to keep the app awake. It only calls /health/live, which never touches the
// database. No alert rule: those are billed per rule per month.
// Deploy on its own (it changes nothing else):
//   az deployment group create -g rg-taperday -f infra/keep-awake.bicep -p insightsName=<appi-...> apiHost=<app-....azurewebsites.net>

@description('The production Application Insights resource (appi-taperday-*). The test reports its results there.')
param insightsName string

@description('The production API host name, without https://.')
param apiHost string

@description('Short name used in the test name.')
param appName string = 'taperday'

@description('Where Azure runs the ping from. West Europe; South Africa has no ping test location.')
param testLocation string = 'emea-nl-ams-azr'

resource insights 'Microsoft.Insights/components@2020-02-02' existing = {
  name: insightsName
}

var testName = 'keep-${appName}-api-awake'
var url = 'https://${apiHost}/health/live'

resource keepAwake 'Microsoft.Insights/webtests@2022-06-15' = {
  name: testName
  location: resourceGroup().location
  kind: 'ping'
  tags: {
    // Ties the test to the Application Insights resource, as the portal does.
    'hidden-link:${insights.id}': 'Resource'
  }
  properties: {
    SyntheticMonitorId: testName
    Name: 'Keep the API awake'
    Description: 'Calls /health/live every 5 minutes so the free App Service plan keeps the API loaded for reminders.'
    Enabled: true
    Kind: 'ping'
    Frequency: 300
    // A cold start can take a while; the request still wakes the app even if this run times out.
    Timeout: 120
    RetryEnabled: false
    Locations: [
      { Id: testLocation }
    ]
    Configuration: {
      WebTest: '<WebTest Name="${testName}" Id="${guid(testName)}" Enabled="True" CssProjectStructure="" CssIteration="" Timeout="120" WorkItemIds="" xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010" Description="" CredentialUserName="" CredentialPassword="" PreAuthenticate="True" Proxy="default" StopOnError="False" RecordedResultFile="" ResultsLocale=""><Items><Request Method="GET" Guid="${guid(url)}" Version="1.1" Url="${url}" ThinkTime="0" Timeout="120" ParseDependentRequests="False" FollowRedirects="True" RecordResult="True" Cache="False" ResponseTimeGoal="0" Encoding="utf-8" ExpectedHttpStatusCode="200" ExpectedResponseUrl="" ReportingName="" IgnoreHttpStatusCode="False" /></Items></WebTest>'
    }
  }
}

output testId string = keepAwake.id
