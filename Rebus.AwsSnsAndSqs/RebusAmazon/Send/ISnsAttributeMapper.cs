namespace Rebus.AwsSnsAndSqs.RebusAmazon.Send
{
    using System;
    using System.Collections.Generic;
    using Amazon.SimpleNotificationService.Model;

    internal interface ISnsAttributeMapper
    {
        /// <summary>
        /// Gets the attributes.
        /// </summary>
        /// <param name="value">The value.</param>
        /// <param name="headers">The outgoing message headers.</param>
        /// <returns></returns>
        IDictionary<string, MessageAttributeValue> GetAttributes(object value, IDictionary<string, string> headers);

        /// <summary>
        ///   Gets the value of the mapper for.
        /// </summary>
        /// <value>
        ///   The value of the mapper for.
        /// </value>
        Type MapperForType { get; }
    }
}
