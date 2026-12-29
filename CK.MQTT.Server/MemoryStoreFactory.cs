using CK.MQTT.Stores;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace CK.MQTT.Server;

public class MemoryStoreFactory : IStoreFactory
{
    readonly Dictionary<string, (ILocalPacketStore, IRemotePacketStore)> _stores = new();
    public ValueTask<(ILocalPacketStore, IRemotePacketStore)> CreateAsync( ProtocolConfiguration pConfig, MQTT3ConfigurationBase config, string storeId, bool resetStore, CancellationToken cancellationToken )
    {
        bool hasExisting = _stores.TryGetValue( storeId, out var currStore );
        bool newSession = resetStore
            || !hasExisting
            || currStore.Item1.ProtocolLevel != pConfig.ProtocolLevel
            || currStore.Item2.ProtocolLevel != pConfig.ProtocolLevel;
        if( newSession )
        {
            if( hasExisting )
            {
                currStore.Item1.Dispose();
                currStore.Item2.Dispose();
            }
            currStore = (new MemoryPacketStore( pConfig, config, ushort.MaxValue ), new MemoryPacketIdStore( pConfig.ProtocolLevel ));
            _stores[storeId] = currStore;
        }
        currStore.Item1.IsRevivedSession = !newSession;
        currStore.Item2.IsRevivedSession = !newSession;
        return new ValueTask<(ILocalPacketStore, IRemotePacketStore)>( currStore );
    }
}
