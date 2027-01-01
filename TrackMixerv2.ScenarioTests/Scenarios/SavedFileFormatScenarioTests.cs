namespace TrackMixerv2.ScenarioTests.Scenarios;

/// <summary>Files as versions up to 2.8.1.0 wrote them.</summary>
public sealed class SavedFileFormatScenarioTests
{
    [Fact]
    public async Task Ratings_from_older_versions_survive_a_load_and_save()
    {
        string path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.json");
        await File.WriteAllTextAsync(path, """
            {"C:\\Clips\\zwei spuren äö 🎮.mkv":{"Rating":4.5,"Sliders":[100.0,37.25]},"C:\\b.mp4":{"Rating":0.0,"Sliders":null},"C:\\c.mp4":{"Rating":"NaN","Sliders":[]},"C:\\d.mp4":null}
            """);
        try
        {
            for (int pass = 0; pass < 2; pass++)
            {
                Dictionary<string, TrackMetadata> loaded = TrackMetadataStore.Load(path);

                Assert.Equal(3, loaded.Count);
                Assert.Equal(4.5, loaded["C:\\Clips\\zwei spuren äö 🎮.mkv"].Rating);
                Assert.Equal([100, 37.25], loaded["C:\\Clips\\zwei spuren äö 🎮.mkv"].Sliders);
                Assert.Empty(loaded["C:\\b.mp4"].Sliders);
                Assert.True(double.IsNaN(loaded["C:\\c.mp4"].Rating));

                await TrackMetadataStore.PersistAsync(loaded, path);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }
}
