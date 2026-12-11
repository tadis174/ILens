using System;
using ExternalLib;

namespace ExternalUser.Keywords
{
    /// <summary>
    /// Calls methods of ExternalLib that take a parameter by reference, with each keyword C#
    /// has for it. The call says that the parameter is passed by reference; which keyword it
    /// has is in ExternalLib alone.
    /// </summary>
    public class Clerk
    {
        private readonly Vault _vault = new Vault();

        // Fields passed to TryTake as its out argument, whose keyword is in ExternalLib alone as
        // well: by TakeFirst itself, by a lambda alone in TakeLater, and by a lambda in TakeBoth,
        // which also stores into its field.
        private string _taken, _later, _both;

        public void TakeFirst() => _vault.TryTake(0, out _taken);

        public Action TakeLater() => () => _vault.TryTake(0, out _later);

        public void TakeBoth()
        {
            _both = "";
            Action take = () => _vault.TryTake(0, out _both);
            take();
        }

        // A field-like event whose subscriber list Quiet passes by reference to Silence.
        public event EventHandler Changed;

        public void Quiet() => _vault.Silence(ref Changed);

        // A property, since what a property uses is asked of its accessors.
        public string First
        {
            get
            {
                _vault.TryTake(0, out string item);
                return item;
            }
        }

        public int Count(Vault vault)
        {
            vault.TryTake(1, out string item);
            int load = 2;
            int total = 3;
            vault.Weigh(in load, ref total);
            return vault.Peek(in load) + total + (item == null ? 0 : 1);
        }
    }
}
